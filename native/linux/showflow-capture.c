// showflow-capture: records a monitor or window on Wayland.
//
// Asks the desktop for permission through xdg-desktop-portal (ScreenCast), connects to the
// PipeWire stream it grants, and writes raw BGRA frames at a steady rate to a FIFO that FFmpeg reads.
// It is a separate process so that a compositor or driver problem cannot take Showflow down.
//
// stderr: one JSON object per line (granted / ready / closed / error). stdin: any line or EOF stops capture.
#define _GNU_SOURCE
#include <errno.h>
#include <fcntl.h>
#include <gio/gio.h>
#include <gio/gunixfdlist.h>
#include <glib-unix.h>
#include <pipewire/pipewire.h>
#include <pthread.h>
#include <signal.h>
#include <spa/debug/types.h>
#include <spa/param/video/format-utils.h>
#include <stdatomic.h>
#include <time.h>

#define BUS "org.freedesktop.portal.Desktop"
#define OBJ "/org/freedesktop/portal/desktop"
#define CAST "org.freedesktop.portal.ScreenCast"

static GMainLoop *loop;
static GDBusConnection *bus;
static char *session_handle;
static const char *opt_fifo, *opt_token;
static int opt_types = 1, opt_fps = 30, opt_node = -1;
static bool opt_cursor = true, opt_cursor_meta;
// Pointer sent beside the picture (cursor_mode 4), for Showflow to redraw sharp at any zoom.
static bool cursor_meta_on, cursor_visible;
static int cursor_x = -1, cursor_y = -1, cursor_shapes;
#define CURSOR_META_SIZE(w, h) (sizeof(struct spa_meta_cursor) + sizeof(struct spa_meta_bitmap) + (w) * (h) * 4)
static atomic_bool stopping;
static int exit_code;

// Latest frame, already converted to tightly packed BGRA at the fixed output size.
static pthread_mutex_t lock = PTHREAD_MUTEX_INITIALIZER;
static uint8_t *latest;
static int out_w, out_h;
static char *new_token;

static struct pw_thread_loop *pw_loop;
static struct pw_stream *stream;
static struct pw_context *context;
static struct pw_core *core;
static struct spa_video_info_raw format;
static pthread_t writer;
static bool writer_started;

static void event(const char *name, const char *message) {
    g_autofree char *esc = g_strescape(message ? message : "", "");
    for (char *c = esc; *c; c++) if ((unsigned char)*c < 32) *c = ' ';
    fprintf(stderr, "{\"event\":\"%s\",\"message\":\"%s\"}\n", name, esc);
    fflush(stderr);
}
static gboolean quit_idle(gpointer p) { (void)p; g_main_loop_quit(loop); return G_SOURCE_REMOVE; }
static void finish(int code) {
    if (atomic_exchange(&stopping, true)) return;
    exit_code = code;
    g_idle_add(quit_idle, NULL);
}
static void fail(const char *code, const char *message) {
    if (atomic_load(&stopping)) return;
    event(code, message);
    finish(2);
}

// ---- frame writer ---------------------------------------------------------------------------
static void *write_frames(void *unused) {
    (void)unused;
    size_t size = (size_t)out_w * out_h * 4;
    uint8_t *copy = malloc(size);
    int fd = -1;
    while (!atomic_load(&stopping) && (fd = open(opt_fifo, O_WRONLY | O_NONBLOCK | O_CLOEXEC)) < 0) {
        if (errno != ENXIO) { fail("error", "Could not open the frame pipe."); free(copy); return NULL; }
        usleep(5000); // FFmpeg has not opened its end yet
    }
    if (fd < 0) { free(copy); return NULL; }
    fcntl(fd, F_SETFL, fcntl(fd, F_GETFL) & ~O_NONBLOCK);
    fcntl(fd, F_SETPIPE_SZ, 1 << 20);
    struct timespec next;
    clock_gettime(CLOCK_MONOTONIC, &next);
    const long step = 1000000000L / opt_fps;
    while (!atomic_load(&stopping)) {
        // Compositors only send frames when something changes, so repeat the latest one.
        pthread_mutex_lock(&lock);
        memcpy(copy, latest, size);
        pthread_mutex_unlock(&lock);
        for (size_t done = 0; done < size;) {
            ssize_t n = write(fd, copy + done, size - done);
            if (n < 0 && errno == EINTR) continue;
            if (n <= 0) { finish(0); goto out; } // reader finished
            done += n;
        }
        struct timespec now;
        clock_gettime(CLOCK_MONOTONIC, &now);
        do { // skip slots we were too slow for; FFmpeg timestamps frames on arrival
            next.tv_nsec += step;
            while (next.tv_nsec >= 1000000000L) { next.tv_nsec -= 1000000000L; next.tv_sec++; }
        } while (next.tv_sec < now.tv_sec || (next.tv_sec == now.tv_sec && next.tv_nsec < now.tv_nsec));
        clock_nanosleep(CLOCK_MONOTONIC, TIMER_ABSTIME, &next, NULL);
    }
out:
    close(fd);
    free(copy);
    return NULL;
}

// ---- PipeWire -------------------------------------------------------------------------------
// Reports where the pointer is, and its picture whenever that changes. Pictures go to a file beside the FIFO.
static void report_cursor(struct spa_buffer *buf, int x0, int y0, int w, int h) {
    struct spa_meta_cursor *mc = spa_buffer_find_meta_data(buf, SPA_META_Cursor, sizeof *mc);
    if (!mc) return;
    if (!spa_meta_cursor_is_valid(mc)) {
        if (cursor_visible) { cursor_visible = false; fprintf(stderr, "{\"event\":\"cursor\",\"visible\":0}\n"); fflush(stderr); }
        return;
    }
    if (mc->bitmap_offset >= sizeof *mc) {
        struct spa_meta_bitmap *bm = SPA_PTROFF(mc, mc->bitmap_offset, struct spa_meta_bitmap);
        int bw = (int)bm->size.width, bh = (int)bm->size.height, bs = bm->stride ? bm->stride : bw * 4;
        if (bm->format && bw > 0 && bh > 0 && bw <= 256 && bh <= 256 && bm->offset >= sizeof *bm) {
            const uint8_t *px = SPA_PTROFF(bm, bm->offset, uint8_t);
            g_autofree char *file = g_strdup_printf("%s.cursor%d", opt_fifo, ++cursor_shapes);
            FILE *f = fopen(file, "wb");
            if (f) {
                for (int y = 0; y < bh; y++) fwrite(px + (size_t)y * bs, 4, bw, f);
                fclose(f);
                bool rgba = bm->format == SPA_VIDEO_FORMAT_RGBA || bm->format == SPA_VIDEO_FORMAT_RGBx;
                fprintf(stderr, "{\"event\":\"cursor-shape\",\"file\":\"%s\",\"w\":%d,\"h\":%d,\"hx\":%d,\"hy\":%d,\"rgba\":%d}\n",
                    file, bw, bh, mc->hotspot.x, mc->hotspot.y, rgba ? 1 : 0);
                fflush(stderr);
            }
        }
    }
    int x = mc->position.x - x0, y = mc->position.y - y0;
    if (!cursor_visible || x != cursor_x || y != cursor_y) {
        cursor_visible = true; cursor_x = x; cursor_y = y;
        fprintf(stderr, "{\"event\":\"cursor\",\"visible\":1,\"x\":%d,\"y\":%d,\"w\":%d,\"h\":%d}\n", x, y, w, h);
        fflush(stderr);
    }
}

static void on_process(void *data) {
    (void)data;
    struct pw_buffer *b = NULL, *n;
    while ((n = pw_stream_dequeue_buffer(stream))) { // keep only the newest
        if (b) pw_stream_queue_buffer(stream, b);
        b = n;
    }
    if (!b) return;
    struct spa_buffer *buf = b->buffer;
    struct spa_data *d = &buf->datas[0];
    if (cursor_meta_on && format.size.width) { // also on pointer-only updates, which carry no picture
        int cx = 0, cy = 0, cw = format.size.width, ch = format.size.height;
        struct spa_meta_region *c = spa_buffer_find_meta_data(buf, SPA_META_VideoCrop, sizeof *c);
        if (c && spa_meta_region_is_valid(c)) { cx = c->region.position.x; cy = c->region.position.y; cw = c->region.size.width; ch = c->region.size.height; }
        report_cursor(buf, cx, cy, cw, ch);
    }
    if (!d->data || !d->chunk || d->chunk->size == 0 || (d->chunk->flags & SPA_CHUNK_FLAG_CORRUPTED) || !format.size.width)
        goto done; // cursor-only or unusable update

    int x0 = 0, y0 = 0, w = format.size.width, h = format.size.height;
    struct spa_meta_region *crop = spa_buffer_find_meta_data(buf, SPA_META_VideoCrop, sizeof *crop);
    if (crop && spa_meta_region_is_valid(crop)) { // window streams use a larger buffer than the window
        x0 = crop->region.position.x; y0 = crop->region.position.y;
        w = crop->region.size.width; h = crop->region.size.height;
        if (x0 < 0 || y0 < 0 || x0 + w > (int)format.size.width || y0 + h > (int)format.size.height) goto done;
    }
    int stride = d->chunk->stride ? d->chunk->stride : (int)format.size.width * 4;
    size_t offset = d->maxsize ? d->chunk->offset % d->maxsize : 0;
    if (w < 2 || h < 2 || stride < (int)format.size.width * 4 ||
        offset + (size_t)stride * (y0 + h - 1) + (size_t)(x0 + w) * 4 > d->maxsize) goto done;
    const uint8_t *src = (const uint8_t *)d->data + offset;

    pthread_mutex_lock(&lock);
    if (!latest) {
        out_w = w & ~1; out_h = h & ~1; // H.264 needs even sizes
        latest = calloc((size_t)out_w * out_h, 4);
    }
    // The output size is fixed for the whole recording. A resized window is fitted and centred.
    int dw = out_w, dh = out_h;
    if ((w & ~1) != out_w || (h & ~1) != out_h) {
        double s = MIN((double)out_w / w, (double)out_h / h);
        dw = MAX(1, (int)(w * s)); dh = MAX(1, (int)(h * s));
        memset(latest, 0, (size_t)out_w * out_h * 4);
    } else { w = out_w; h = out_h; }
    int dx = (out_w - dw) / 2, dy = (out_h - dh) / 2;
    bool swap = format.format == SPA_VIDEO_FORMAT_RGBx || format.format == SPA_VIDEO_FORMAT_RGBA;
    for (int y = 0; y < dh; y++) {
        const uint32_t *s = (const uint32_t *)(src + (size_t)stride * (y0 + (long)y * h / dh)) + x0;
        uint32_t *o = (uint32_t *)latest + (size_t)out_w * (y + dy) + dx;
        if (dw == w && !swap) { memcpy(o, s, (size_t)dw * 4); continue; }
        for (int x = 0; x < dw; x++) {
            uint32_t p = s[dw == w ? x : (long)x * w / dw];
            o[x] = swap ? (p & 0xff00ff00u) | ((p & 0xff) << 16) | ((p >> 16) & 0xff) : p;
        }
    }
    pthread_mutex_unlock(&lock);
    if (!writer_started) {
        writer_started = true;
        fprintf(stderr, "{\"event\":\"ready\",\"width\":%d,\"height\":%d,\"token\":\"%s\"}\n", out_w, out_h, new_token ? new_token : "");
        fflush(stderr);
        pthread_create(&writer, NULL, write_frames, NULL);
    }
done:
    pw_stream_queue_buffer(stream, b);
}

static void on_param_changed(void *data, uint32_t id, const struct spa_pod *param) {
    (void)data;
    if (!param || id != SPA_PARAM_Format) return;
    if (spa_format_video_raw_parse(param, &format) < 0) { fail("error", "The desktop sent an unknown video format."); return; }
    uint8_t mem[1024];
    struct spa_pod_builder b = SPA_POD_BUILDER_INIT(mem, sizeof mem);
    const struct spa_pod *params[3];
    params[0] = spa_pod_builder_add_object(&b, SPA_TYPE_OBJECT_ParamBuffers, SPA_PARAM_Buffers,
        SPA_PARAM_BUFFERS_buffers, SPA_POD_CHOICE_RANGE_Int(4, 2, 8),
        SPA_PARAM_BUFFERS_dataType, SPA_POD_CHOICE_FLAGS_Int((1 << SPA_DATA_MemFd) | (1 << SPA_DATA_MemPtr)));
    params[1] = spa_pod_builder_add_object(&b, SPA_TYPE_OBJECT_ParamMeta, SPA_PARAM_Meta,
        SPA_PARAM_META_type, SPA_POD_Id(SPA_META_VideoCrop),
        SPA_PARAM_META_size, SPA_POD_Int(sizeof(struct spa_meta_region)));
    int n = 2;
    if (cursor_meta_on)
        params[n++] = spa_pod_builder_add_object(&b, SPA_TYPE_OBJECT_ParamMeta, SPA_PARAM_Meta,
            SPA_PARAM_META_type, SPA_POD_Id(SPA_META_Cursor),
            SPA_PARAM_META_size, SPA_POD_CHOICE_RANGE_Int(CURSOR_META_SIZE(64, 64), CURSOR_META_SIZE(1, 1), CURSOR_META_SIZE(256, 256)));
    pw_stream_update_params(stream, params, n);
}

static void on_state(void *data, enum pw_stream_state old, enum pw_stream_state state, const char *error) {
    (void)data;
    if (state == PW_STREAM_STATE_ERROR) fail("error", error ? error : "The screen stream failed.");
    else if (state == PW_STREAM_STATE_UNCONNECTED && old > PW_STREAM_STATE_CONNECTING) { event("closed", "Screen sharing was stopped by the desktop."); finish(0); }
}
static const struct pw_stream_events stream_events = {
    PW_VERSION_STREAM_EVENTS, .state_changed = on_state, .param_changed = on_param_changed, .process = on_process,
};

static void connect_pipewire(int fd, uint32_t node) {
    event("granted", ""); // the user has chosen; from here on a picture should arrive within moments
    pw_loop = pw_thread_loop_new("showflow-capture", NULL);
    context = pw_context_new(pw_thread_loop_get_loop(pw_loop), NULL, 0);
    pw_thread_loop_lock(pw_loop);
    pw_thread_loop_start(pw_loop);
    core = fd >= 0 ? pw_context_connect_fd(context, fd, NULL, 0) : pw_context_connect(context, NULL, 0);
    if (!core) { pw_thread_loop_unlock(pw_loop); fail("error", "Could not connect to PipeWire."); return; }
    static struct spa_hook hook;
    stream = pw_stream_new(core, "Showflow", pw_properties_new(PW_KEY_MEDIA_TYPE, "Video",
        PW_KEY_MEDIA_CATEGORY, "Capture", PW_KEY_MEDIA_ROLE, "Screen", NULL));
    pw_stream_add_listener(stream, &hook, &stream_events, NULL);
    uint8_t mem[1024];
    struct spa_pod_builder b = SPA_POD_BUILDER_INIT(mem, sizeof mem);
    const struct spa_pod *params[1];
    params[0] = spa_pod_builder_add_object(&b, SPA_TYPE_OBJECT_Format, SPA_PARAM_EnumFormat,
        SPA_FORMAT_mediaType, SPA_POD_Id(SPA_MEDIA_TYPE_video),
        SPA_FORMAT_mediaSubtype, SPA_POD_Id(SPA_MEDIA_SUBTYPE_raw),
        SPA_FORMAT_VIDEO_format, SPA_POD_CHOICE_ENUM_Id(5, SPA_VIDEO_FORMAT_BGRx, SPA_VIDEO_FORMAT_BGRx,
            SPA_VIDEO_FORMAT_BGRA, SPA_VIDEO_FORMAT_RGBx, SPA_VIDEO_FORMAT_RGBA),
        SPA_FORMAT_VIDEO_size, SPA_POD_CHOICE_RANGE_Rectangle(&SPA_RECTANGLE(1920, 1080), &SPA_RECTANGLE(1, 1), &SPA_RECTANGLE(16384, 16384)),
        SPA_FORMAT_VIDEO_framerate, SPA_POD_CHOICE_RANGE_Fraction(&SPA_FRACTION(opt_fps, 1), &SPA_FRACTION(0, 1), &SPA_FRACTION(240, 1)));
    if (pw_stream_connect(stream, PW_DIRECTION_INPUT, node, PW_STREAM_FLAG_AUTOCONNECT | PW_STREAM_FLAG_MAP_BUFFERS, params, 1) < 0)
        fail("error", "Could not open the screen stream.");
    pw_thread_loop_unlock(pw_loop);
}

// ---- portal ---------------------------------------------------------------------------------
typedef void (*Reply)(GVariant *results);
typedef struct { Reply next; guint sub; } Pending;

static void on_response(GDBusConnection *c, const char *s, const char *o, const char *i, const char *n, GVariant *params, gpointer data) {
    (void)s; (void)o; (void)i; (void)n;
    Pending *p = data;
    guint32 code; g_autoptr(GVariant) results = NULL;
    g_variant_get(params, "(u@a{sv})", &code, &results);
    Reply next = p->next;
    g_dbus_connection_signal_unsubscribe(c, p->sub);
    if (code == 1) { fail("cancelled", "Screen selection was cancelled."); return; }
    if (code != 0) { fail("error", "The desktop refused the screen capture request."); return; }
    next(results);
}
static char *unique_token(void) { static int n; return g_strdup_printf("showflow%d_%d", getpid(), ++n); }

static void on_called(GObject *src, GAsyncResult *res, gpointer data) {
    (void)data;
    g_autoptr(GError) err = NULL;
    g_autoptr(GVariant) r = g_dbus_connection_call_finish(G_DBUS_CONNECTION(src), res, &err);
    if (!r) fail("no-portal", err->message);
}
// Subscribes before calling, as the portal documentation requires, so the reply cannot be missed.
static void request(const char *method, GVariant *args, const char *token, Reply next) {
    g_autofree char *sender = g_strdup(g_dbus_connection_get_unique_name(bus) + 1);
    g_strdelimit(sender, ".", '_');
    g_autofree char *path = g_strdup_printf(OBJ "/request/%s/%s", sender, token);
    Pending *p = g_new0(Pending, 1);
    p->next = next;
    p->sub = g_dbus_connection_signal_subscribe(bus, BUS, "org.freedesktop.portal.Request", "Response", path, NULL, 0, on_response, p, g_free);
    g_dbus_connection_call(bus, BUS, OBJ, CAST, method, args, NULL, 0, -1, NULL, on_called, NULL);
}

static void started(GVariant *results) {
    g_autoptr(GVariant) streams = g_variant_lookup_value(results, "streams", G_VARIANT_TYPE("a(ua{sv})"));
    if (!streams || g_variant_n_children(streams) == 0) { fail("error", "No screen was selected."); return; }
    g_variant_lookup(results, "restore_token", "s", &new_token);
    guint32 node; g_autoptr(GVariant) first = g_variant_get_child_value(streams, 0);
    g_variant_get(first, "(u@a{sv})", &node, NULL);
    g_autoptr(GError) err = NULL; g_autoptr(GUnixFDList) fds = NULL;
    GVariantBuilder o; g_variant_builder_init(&o, G_VARIANT_TYPE_VARDICT);
    g_autoptr(GVariant) r = g_dbus_connection_call_with_unix_fd_list_sync(bus, BUS, OBJ, CAST, "OpenPipeWireRemote",
        g_variant_new("(oa{sv})", session_handle, &o), G_VARIANT_TYPE("(h)"), 0, -1, NULL, &fds, NULL, &err);
    if (!r) { fail("error", err->message); return; }
    gint32 index; g_variant_get(r, "(h)", &index);
    int fd = g_unix_fd_list_get(fds, index, &err);
    if (fd < 0) { fail("error", err->message); return; }
    connect_pipewire(fd, node);
}
static void selected(GVariant *results) {
    (void)results;
    g_autofree char *token = unique_token();
    GVariantBuilder o; g_variant_builder_init(&o, G_VARIANT_TYPE_VARDICT);
    g_variant_builder_add(&o, "{sv}", "handle_token", g_variant_new_string(token));
    request("Start", g_variant_new("(osa{sv})", session_handle, "", &o), token, started);
}
static void on_closed(GDBusConnection *c, const char *s, const char *o, const char *i, const char *n, GVariant *p, gpointer d) {
    (void)c; (void)s; (void)o; (void)i; (void)n; (void)p; (void)d;
    if (!atomic_load(&stopping)) event("closed", "Screen sharing was stopped by the desktop.");
    finish(0);
}
static guint32 portal_uint(const char *name) {
    g_autoptr(GVariant) r = g_dbus_connection_call_sync(bus, BUS, OBJ, "org.freedesktop.DBus.Properties", "Get",
        g_variant_new("(ss)", CAST, name), G_VARIANT_TYPE("(v)"), 0, 10000, NULL, NULL);
    if (!r) return 0;
    g_autoptr(GVariant) v = NULL; g_variant_get(r, "(v)", &v);
    return g_variant_is_of_type(v, G_VARIANT_TYPE_UINT32) ? g_variant_get_uint32(v) : 0;
}
static void created(GVariant *results) {
    if (!g_variant_lookup(results, "session_handle", "s", &session_handle)) { fail("error", "The portal returned no session."); return; }
    g_dbus_connection_signal_subscribe(bus, BUS, "org.freedesktop.portal.Session", "Closed", session_handle, NULL, 0, on_closed, NULL, NULL);
    g_autofree char *token = unique_token();
    GVariantBuilder o; g_variant_builder_init(&o, G_VARIANT_TYPE_VARDICT);
    g_variant_builder_add(&o, "{sv}", "handle_token", g_variant_new_string(token));
    guint32 available = portal_uint("AvailableSourceTypes"), types = opt_types;
    if (available && !(available & types)) { fail("unsupported", "This desktop cannot share that kind of source."); return; }
    g_variant_builder_add(&o, "{sv}", "types", g_variant_new_uint32(available ? types & available : types));
    g_variant_builder_add(&o, "{sv}", "multiple", g_variant_new_boolean(FALSE));
    guint32 cursors = portal_uint("AvailableCursorModes"), cursor = opt_cursor ? 2 : 1;
    if (opt_cursor_meta && (cursors & 4)) { cursor = 4; cursor_meta_on = true; }
    if (cursors & cursor) g_variant_builder_add(&o, "{sv}", "cursor_mode", g_variant_new_uint32(cursor));
    fprintf(stderr, "{\"event\":\"cursor-mode\",\"mode\":\"%s\"}\n", cursor_meta_on ? "metadata" : (cursors & cursor) && cursor == 2 ? "embedded" : "hidden");
    fflush(stderr);
    if (portal_uint("version") >= 4) { // lets pause/resume reopen the same source without asking again
        g_variant_builder_add(&o, "{sv}", "persist_mode", g_variant_new_uint32(1));
        if (opt_token && *opt_token) g_variant_builder_add(&o, "{sv}", "restore_token", g_variant_new_string(opt_token));
    }
    request("SelectSources", g_variant_new("(oa{sv})", session_handle, &o), token, selected);
}

static gboolean on_stdin(GIOChannel *ch, GIOCondition cond, gpointer d) {
    (void)ch; (void)cond; (void)d;
    finish(0);
    return G_SOURCE_REMOVE;
}
static gboolean on_signal(gpointer d) { (void)d; finish(0); return G_SOURCE_REMOVE; }

static bool request_session(void) {
    g_autoptr(GError) err = NULL;
    bus = g_bus_get_sync(G_BUS_TYPE_SESSION, NULL, &err);
    if (!bus) { event("no-portal", err->message); return false; }
    g_autofree char *token = unique_token(), *session = unique_token();
    GVariantBuilder o; g_variant_builder_init(&o, G_VARIANT_TYPE_VARDICT);
    g_variant_builder_add(&o, "{sv}", "handle_token", g_variant_new_string(token));
    g_variant_builder_add(&o, "{sv}", "session_handle_token", g_variant_new_string(session));
    request("CreateSession", g_variant_new("(a{sv})", &o), token, created);
    return true;
}

int main(int argc, char **argv) {
    for (int i = 1; i < argc; i++) {
        if (!strcmp(argv[i], "--no-cursor")) { opt_cursor = false; continue; }
        if (!strcmp(argv[i], "--cursor-metadata")) { opt_cursor_meta = true; continue; }
        if (i + 1 >= argc) return 64;
        const char *v = argv[i + 1];
        if (!strcmp(argv[i], "--fifo")) opt_fifo = v;
        else if (!strcmp(argv[i], "--fps")) opt_fps = CLAMP(atoi(v), 1, 120);
        else if (!strcmp(argv[i], "--source")) opt_types = !strcmp(v, "window") ? 2 : 1;
        else if (!strcmp(argv[i], "--node")) opt_node = atoi(v); // tests: read a PipeWire video node directly
        else if (!strcmp(argv[i], "--token")) opt_token = v;
        else return 64;
        i++;
    }
    if (!opt_fifo) { fprintf(stderr, "usage: showflow-capture --fifo PATH [--source monitor|window] [--fps N] [--token T] [--no-cursor] [--cursor-metadata]\n"); return 64; }
    signal(SIGPIPE, SIG_IGN);
    pw_init(&argc, &argv);
    loop = g_main_loop_new(NULL, FALSE);
    g_io_add_watch(g_io_channel_unix_new(0), G_IO_IN | G_IO_HUP | G_IO_ERR, on_stdin, NULL);
    g_unix_signal_add(SIGTERM, on_signal, NULL);
    g_unix_signal_add(SIGINT, on_signal, NULL);

    if (opt_node >= 0) connect_pipewire(-1, opt_node);
    else if (!request_session()) return 2;
    g_main_loop_run(loop);

    // Leave properly: a client that just vanishes can leave the picture source waiting for it for ever,
    // and the next recording would then get no picture.
    if (pw_loop) {
        pw_thread_loop_lock(pw_loop);
        if (stream) { pw_stream_disconnect(stream); pw_stream_destroy(stream); stream = NULL; }
        if (core) { pw_core_disconnect(core); core = NULL; }
        pw_thread_loop_unlock(pw_loop);
        pw_thread_loop_stop(pw_loop);
        pw_context_destroy(context);
        pw_thread_loop_destroy(pw_loop);
    }
    if (session_handle) g_dbus_connection_call_sync(bus, BUS, session_handle, "org.freedesktop.portal.Session", "Close", NULL, NULL, 0, 2000, NULL, NULL);
    if (writer_started) { // the writer may be blocked on a reader that has stopped reading
        struct timespec until; clock_gettime(CLOCK_REALTIME, &until); until.tv_sec += 2;
        pthread_timedjoin_np(writer, NULL, &until);
    }
    _exit(exit_code);
}
