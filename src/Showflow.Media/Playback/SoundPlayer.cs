namespace Showflow.Media.Playback;

public static class SoundPlayer
{
    /// <summary>Plays a short sound file to its end.</summary>
    public static Task PlayAsync(string file, CancellationToken ct = default) => Task.Run(async () =>
    {
        var pcm = await FFmpeg.RunAsync(["-i", file, "-f", "s16le", "-ar", "48000", "-ac", "2", "pipe:1"], ct);
        using var output = AudioOutput.TryOpen() ?? throw new MediaException("No sound device was found.");
        const int block = AudioOutput.BlockFrames * AudioOutput.FrameBytes;
        for (var at = 0; at < pcm.Length;)
        {
            if (!output.CanQueue) { output.Play(); await Task.Delay(10, ct); continue; }
            output.Queue(pcm.AsSpan(at, Math.Min(block, pcm.Length - at) & ~3));
            at += block;
        }
        output.Play();
        for (var length = pcm.Length / AudioOutput.FrameBytes / (double)AudioOutput.Rate; output.PlayedSeconds < length - 0.01 && output.QueuedBlocks > 0;) await Task.Delay(10, ct);
    }, ct);
}
