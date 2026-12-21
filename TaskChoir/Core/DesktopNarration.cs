using System.Diagnostics;
using System.Windows.Threading;
using static TaskChoir.Words;

namespace TaskChoir;

internal interface INarration : IDisposable
{
    void Speak(string text, bool chinese, Action<bool> finished);
}

// One local Windows voice per playback. Explicit file output is used for
// component tests. Never interpret model text as SAPI XML or as a filename.
internal sealed class DesktopNarration : INarration
{
    private const int Async = 1, Purge = 2, PlainText = 16;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(110) };
    private readonly Stopwatch elapsed = new();
    private readonly string? wave;
    private object? speaker, output;
    private Action<bool>? done;
    private bool closed;

    internal DesktopNarration() { }
    internal DesktopNarration(string path) => wave = path ?? throw new ArgumentNullException(nameof(path));
    internal static string Excerpt(string text)
    {
        if (SensitiveText.Detected(text))
            throw new InvalidOperationException(T("答复可能含凭据，已跳过朗读。", "Possible credentials. Speech skipped."));
        const int length = 900;
        if (text.Length <= length) return text;
        int cut = text.LastIndexOfAny(['。', '！', '？', '.', '?', '!', '\n'], length - 1, 300) + 1;
        if (cut == 0) cut = TextLimits.Boundary(text, length) ? length : length - 1;
        return text[..cut].TrimEnd();
    }

    public void Speak(string text, bool chinese, Action<bool> finished)
    {
        if (closed || speaker != null || string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException();
        string words = Excerpt(text);
        object? catalog = null, voice = null, format = null;
        try
        {
            speaker = DesktopDictation.Create("SAPI.SpVoice");
            dynamic tts = speaker;
            if (wave != null)
            {
                output = DesktopDictation.Create("SAPI.SpFileStream");
                format = DesktopDictation.Create("SAPI.SpAudioFormat");
                ((dynamic)format).Type = 22;
                ((dynamic)output).Format = (dynamic)format;
                ((dynamic)output).Open(wave, 3, false);
                tts.AudioOutputStream = (dynamic)output;
            }
            catalog = tts.GetVoices(chinese ? "Language=804" : "Language=409", "");
            if (((dynamic)catalog).Count == 0)
                throw new InvalidOperationException(T("找不到所选语言的 Windows 本机声音。", "No Windows voice for this language."));
            voice = ((dynamic)catalog).Item(0);
            tts.Voice = (dynamic)voice;
            done = finished;
            tts.Speak(words, Async | PlainText);
            elapsed.Restart();
            timer.Tick += Poll;
            timer.Start();
        }
        catch
        {
            Dispose();
            throw;
        }
        finally
        {
            DesktopDictation.Release(voice);
            DesktopDictation.Release(catalog);
            DesktopDictation.Release(format);
        }
    }

    private void Poll(object? sender, EventArgs args)
    {
        if (closed) return;
        bool complete;
        try
        {
            complete = ((dynamic)speaker!).WaitUntilDone(0);
            if (!complete && elapsed.Elapsed < TimeSpan.FromMinutes(3)) return;
        }
        catch (Exception) { complete = false; }
        var notify = done;
        Finish(!complete);
        notify?.Invoke(complete);
    }

    public void Dispose() => Finish(true);

    private void Finish(bool cancel)
    {
        if (closed) return;
        closed = true;
        timer.Stop();
        timer.Tick -= Poll;
        done = null;
        if (cancel && speaker != null)
            try { ((dynamic)speaker).Speak("", Async | Purge | PlainText); } catch (Exception) { }
        DesktopDictation.Release(speaker);
        if (output != null)
        {
            try { ((dynamic)output).Close(); } catch (Exception) { }
            DesktopDictation.Release(output);
        }
        speaker = output = null;
    }
}
