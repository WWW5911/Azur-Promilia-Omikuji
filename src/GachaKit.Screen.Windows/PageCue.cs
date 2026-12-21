using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using GachaKit.Screen;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace GachaKit.Screen.Windows;

/// <summary>
/// Sounds for the screen reader, so the player knows how it goes without watching the app: one when a page is
/// kept, so the next can be turned, and one when a page could not be read. A game may supply its own sound
/// files, in any format Windows plays, such as MP3; without them a short chime is built in memory.
/// </summary>
public sealed partial class PageCue : IPageCue
{
    private const uint SndAsync = 0x0001;
    private const uint SndNoDefault = 0x0002;
    private const uint SndMemory = 0x0004;

    // Pinned for the life of the process: PlaySound reads the bytes after returning when it plays asynchronously.
    private static readonly Lazy<GCHandle> KeptTone = new(() => GCHandle.Alloc(Tone([(1319, 0.045), (1760, 0.07)]), GCHandleType.Pinned));
    private static readonly Lazy<GCHandle> FailedTone = new(() => GCHandle.Alloc(Tone([(523, 0.09), (392, 0.12)]), GCHandleType.Pinned));

    private readonly MediaPlayer? _kept;
    private readonly MediaPlayer? _failed;

    /// <param name="keptSound">The sound file for a kept page, or null for the built-in chime.</param>
    /// <param name="failedSound">The sound file for a page that could not be read, or null for the built-in chime.</param>
    public PageCue(byte[]? keptSound = null, byte[]? failedSound = null)
    {
        _kept = Player(keptSound);
        _failed = Player(failedSound);
    }

    public void PageKept() => Play(_kept, KeptTone);

    public void PageFailed() => Play(_failed, FailedTone);

    private static void Play(MediaPlayer? player, Lazy<GCHandle> tone)
    {
        if (player is null)
        {
            PlaySound(tone.Value.AddrOfPinnedObject(), 0, SndAsync | SndMemory | SndNoDefault);
            return;
        }
        // Starting over cuts off a sound still playing, as turning pages quickly should.
        player.PlaybackSession.Position = TimeSpan.Zero;
        player.Play();
    }

    /// <summary>A player loaded once with the file, so each cue starts without decoding it again.</summary>
    private static MediaPlayer? Player(byte[]? sound)
    {
        if (sound is not { Length: > 0 })
        {
            return null;
        }
        var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(sound);
            writer.StoreAsync().AsTask().GetAwaiter().GetResult();
            writer.DetachStream();
        }
        stream.Seek(0);
        return new MediaPlayer
        {
            Source = MediaSource.CreateFromStream(stream, ""),
            AutoPlay = false,
            // A notification sound, not music: it should not show in the system's media controls.
            CommandManager = { IsEnabled = false },
        };
    }

    /// <summary>A 16-bit mono WAV of sine notes, each faded in and out so it does not click.</summary>
    private static byte[] Tone((double Frequency, double Seconds)[] notes)
    {
        const int rate = 44100;
        var samples = new List<short>();
        foreach (var (frequency, seconds) in notes)
        {
            var count = (int)(rate * seconds);
            for (var i = 0; i < count; i++)
            {
                var fade = Math.Min(1.0, Math.Min(i, count - i) / (rate * 0.008));
                samples.Add((short)(Math.Sin(2 * Math.PI * frequency * i / rate) * fade * 0.35 * short.MaxValue));
            }
        }
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + (samples.Count * 2));
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(rate);
        writer.Write(rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(samples.Count * 2);
        samples.ForEach(writer.Write);
        writer.Flush();
        return stream.ToArray();
    }

    [LibraryImport("winmm.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PlaySound(nint sound, nint module, uint flags);
}
