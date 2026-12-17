#!/bin/bash
# Runs a command in a private PipeWire session (no desktop or sound card needed) that offers:
#   - a moving 1280x720 test picture as video node $SHOWFLOW_TEST_NODE
#   - a "microphone" playing a 440 Hz tone and a default output whose sound can be recorded
# Ubuntu packages: pipewire pipewire-pulse wireplumber pulseaudio-utils dbus-x11 gstreamer1.0-pipewire
#                  gstreamer1.0-tools gstreamer1.0-plugins-base gstreamer1.0-plugins-good
set -u
export XDG_RUNTIME_DIR="$(mktemp -d)"; chmod 700 "$XDG_RUNTIME_DIR"
export PIPEWIRE_RUNTIME_DIR="$XDG_RUNTIME_DIR" PULSE_SERVER="unix:$XDG_RUNTIME_DIR/pulse/native" PULSE_RUNTIME_PATH="$XDG_RUNTIME_DIR/pulse"
inner='
d="$XDG_RUNTIME_DIR"; pids=""
bg() { "$@" > "$d/$(basename "$1").log" 2>&1 < /dev/null & pids="$pids $!"; }
bg pipewire; sleep 0.5; bg wireplumber -c main.conf; bg wireplumber -c policy.conf; bg pipewire-pulse; sleep 1.5
pactl load-module module-null-sink sink_name=speakers sink_properties=device.description=Speakers >/dev/null
pactl load-module module-null-sink sink_name=micsink >/dev/null
pactl load-module module-remap-source master=micsink.monitor source_name=testmic source_properties=device.description=TestMic >/dev/null
pactl set-default-sink speakers; pactl set-default-source testmic
bg gst-launch-1.0 -q audiotestsrc is-live=true freq=440 volume=0.5 ! audioconvert ! pulsesink device=micsink
(gst-launch-1.0 -q audiotestsrc is-live=true freq=1000 volume=0.3 ! audioconvert ! pulsesink device=speakers > /dev/null 2>&1 < /dev/null & echo $! > "$d/pid2")
pids="$pids $(cat "$d/pid2")"
(gst-launch-1.0 -q videotestsrc is-live=true pattern=ball ! video/x-raw,format=BGRx,width=1280,height=720,framerate=30/1 ! pipewiresink mode=provide stream-properties="p,node.name=showflow-test,media.class=Video/Source" > "$d/video.log" 2>&1 < /dev/null & echo $! > "$d/pid3")
pids="$pids $(cat "$d/pid3")"; sleep 2
# Links can be lost while the session manager is still starting, so make sure both test sounds are audible.
for source in testmic speakers.monitor; do
  for try in 1 2 3 4 5; do
    peak=$(timeout 3 parecord --raw --format=s16le --channels=1 -d $source 2>/dev/null | head -c 48000 | od -An -v -t d2 | tr -s " " "\n" | sort -n | tail -1)
    [ "${peak:-0}" -gt 1000 ] && break
    echo "test rig: $source is silent (try $try)" >&2
    [ $source = testmic ] && { gst-launch-1.0 -q audiotestsrc is-live=true freq=440 volume=0.5 ! audioconvert ! pulsesink device=micsink > /dev/null 2>&1 < /dev/null & pids="$pids $!"; }
    sleep 1
  done
done
export SHOWFLOW_TEST_NODE=$(pw-dump | python3 -c "import json,sys; print(next((o[\"id\"] for o in json.load(sys.stdin) if o.get(\"info\",{}) and (o[\"info\"].get(\"props\") or {}).get(\"node.name\")==\"showflow-test\"), \"\"))")
"$@"; code=$?
kill $pids 2>/dev/null
exit $code'
exec dbus-run-session -- bash -c "$inner" _ "$@"
