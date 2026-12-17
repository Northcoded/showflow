using System.Runtime.InteropServices;

namespace Showflow.Media.Playback;

/// <summary>Plays 48 kHz stereo 16-bit sound through the bundled OpenAL Soft (WASAPI on Windows, PipeWire or PulseAudio on Linux).</summary>
internal sealed unsafe class AudioOutput : IDisposable
{
    public const int Rate = 48000, FrameBytes = 4, BlockFrames = 2400, Blocks = 6;
    private static readonly nint Lib = Load();
    private readonly nint _device, _context;
    private readonly uint _source;
    private readonly Stack<uint> _free = new();
    private readonly Queue<(uint Buffer, int Frames)> _queued = new();
    private long _finished;

    private static nint Load()
    {
        foreach (var name in OperatingSystem.IsWindows() ? new[] { "soft_oal.dll", "OpenAL32.dll" } : ["libopenal.so", "libopenal.so.1"])
            if (NativeLibrary.TryLoad(name, typeof(AudioOutput).Assembly, null, out var h)) return h;
        return 0;
    }
    private static nint F(string name) => NativeLibrary.GetExport(Lib, name);

    public static bool LibraryFound => Lib != 0;
    public static AudioOutput? TryOpen()
    {
        if (Lib == 0) return null;
        try { return new AudioOutput(); } catch (Exception e) when (e is InvalidOperationException or EntryPointNotFoundException) { return null; }
    }
    private AudioOutput()
    {
        _device = ((delegate* unmanaged<byte*, nint>)F("alcOpenDevice"))(null);
        if (_device == 0) throw new InvalidOperationException("No sound output.");
        _context = ((delegate* unmanaged<nint, int*, nint>)F("alcCreateContext"))(_device, null);
        Current();
        uint s; ((delegate* unmanaged<int, uint*, void>)F("alGenSources"))(1, &s); _source = s;
        for (var i = 0; i < Blocks; i++) { uint b; ((delegate* unmanaged<int, uint*, void>)F("alGenBuffers"))(1, &b); _free.Push(b); }
    }
    private void Current() => ((delegate* unmanaged<nint, byte>)F("alcMakeContextCurrent"))(_context);
    private int Get(int what) { int v; ((delegate* unmanaged<uint, int, int*, void>)F("alGetSourcei"))(_source, what, &v); return v; }

    private void Reclaim()
    {
        for (var n = Get(0x1016); n > 0 && _queued.Count > 0; n--) // AL_BUFFERS_PROCESSED
        {
            uint b; ((delegate* unmanaged<uint, int, uint*, void>)F("alSourceUnqueueBuffers"))(_source, 1, &b);
            _finished += _queued.Dequeue().Frames; _free.Push(b);
        }
    }
    public bool CanQueue { get { Reclaim(); return _free.Count > 0; } }
    public int QueuedBlocks => _queued.Count;
    public void Queue(ReadOnlySpan<byte> pcm)
    {
        var b = _free.Pop();
        fixed (byte* p = pcm) ((delegate* unmanaged<uint, int, void*, int, int, void>)F("alBufferData"))(b, 0x1103, p, pcm.Length, Rate);
        ((delegate* unmanaged<uint, int, uint*, void>)F("alSourceQueueBuffers"))(_source, 1, &b);
        _queued.Enqueue((b, pcm.Length / FrameBytes));
    }
    /// <summary>Starts, or continues after running dry.</summary>
    public void Play() { if (_queued.Count > 0 && Get(0x1010) != 0x1012) ((delegate* unmanaged<uint, void>)F("alSourcePlay"))(_source); }
    public double PlayedSeconds { get { Reclaim(); return (_finished + (Get(0x1010) == 0x1012 ? Get(0x1025) : 0)) / (double)Rate; } } // AL_SAMPLE_OFFSET
    public void Dispose()
    {
        Current();
        ((delegate* unmanaged<uint, void>)F("alSourceStop"))(_source);
        uint s = _source; ((delegate* unmanaged<int, uint*, void>)F("alDeleteSources"))(1, &s);
        while (_queued.TryDequeue(out var q)) _free.Push(q.Buffer);
        while (_free.TryPop(out var b)) ((delegate* unmanaged<int, uint*, void>)F("alDeleteBuffers"))(1, &b);
        ((delegate* unmanaged<nint, byte>)F("alcMakeContextCurrent"))(0);
        ((delegate* unmanaged<nint, void>)F("alcDestroyContext"))(_context);
        ((delegate* unmanaged<nint, byte>)F("alcCloseDevice"))(_device);
    }
}
