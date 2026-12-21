using System.Runtime.InteropServices;
using System.Windows.Threading;
using static TaskChoir.Words;

namespace TaskChoir;

internal enum SpeechSignal { Partial, Phrase, Volume, Missed, End }
internal sealed record SpeechUpdate(SpeechSignal Signal, string Text = "", int Level = 0, bool Command = false);
internal interface IDictation : IDisposable
{
    void Start(bool chinese, Action<SpeechUpdate> receive);
}

// Windows desktop speech, private recognizer and grammar per listening period.
// No shared recognizer, audio file, network fallback or machine-wide hotkey.
internal sealed class DesktopDictation : IDictation
{
    // _ISpeechRecoContextEvents, DISPID_SRCE* in Windows SDK sapiaut.idl.
    private static readonly Guid Events = new("7B8FCB42-0E9D-4F00-A048-7B04D6179D3D");
    private readonly Dispatcher owner = Dispatcher.CurrentDispatcher;
    private readonly string? wave;
    private readonly List<(int Id, Delegate Handler)> listeners = [];
    private object? engine, input, context, grammar;
    private Action<SpeechUpdate>? receive;
    private bool closed;

    internal DesktopDictation() { }

    // The isolated audio check supplies a WAV file. Never fall back to the mic.
    internal DesktopDictation(string wave) => this.wave = wave ?? throw new ArgumentNullException(nameof(wave));

    internal static object Create(string id)
    {
        var type = Type.GetTypeFromProgID(id);
        return (type == null ? null : Activator.CreateInstance(type)) ??
            throw new InvalidOperationException(T("此设备未安装 Windows 桌面语音组件。", "Windows desktop speech is unavailable."));
    }

    internal static void Release(object? obj)
    {
        if (obj != null && Marshal.IsComObject(obj))
            try { Marshal.ReleaseComObject(obj); } catch (COMException) { }
    }

    private void On(int id, Delegate callback)
    {
        ComEventsHelper.Combine(context!, Events, id, callback);
        listeners.Add((id, callback));
    }
    private void Post(SpeechUpdate update)
    {
        if (!closed && !owner.HasShutdownStarted)
            owner.BeginInvoke(() => { if (!closed) receive?.Invoke(update); }, DispatcherPriority.Normal);
    }
    private void Text(object result, bool final)
    {
        object? phrase = null;
        try
        {
            if (closed) return;
            phrase = ((dynamic)result).PhraseInfo;
            string value = ((dynamic)phrase).GetText(0, -1, true);
            bool command = false;
            if (final)
            {
                object? rule = null;
                try
                {
                    rule = ((dynamic)phrase).Rule;
                    command = ((dynamic)rule).Name == "TaskChoirControl";
                }
                catch (Exception) { }
                finally { Release(rule); }
            }
            if (!string.IsNullOrWhiteSpace(value))
                Post(new(final ? SpeechSignal.Phrase : SpeechSignal.Partial, value.Trim(), Command: command));
        }
        catch (Exception)
        {
            if (final) Post(new(SpeechSignal.Missed));
        }
        finally { Release(phrase); Release(result); }
    }

    public void Start(bool chinese, Action<SpeechUpdate> publish)
    {
        owner.VerifyAccess();
        if (closed || engine != null) throw new InvalidOperationException();
        receive = publish;
        object? catalog = null, recognizer = null;
        try
        {
            engine = Create("SAPI.SpInprocRecognizer");
            dynamic sr = engine;
            sr.State = 0;
            catalog = sr.GetRecognizers(chinese ? "Language=804" : "Language=409", "");
            if (((dynamic)catalog).Count < 1)
                throw new InvalidOperationException(chinese ?
                    T("未找到本机普通话识别引擎。请安装中文语音包，或改用键盘。", "Install Chinese speech recognition or type instead.") :
                    T("未找到本机美式英语识别引擎。请安装英语语音包，或改用键盘。", "Install US English speech recognition or type instead."));
            recognizer = ((dynamic)catalog).Item(0);
            sr.Recognizer = (dynamic)recognizer;
            if (wave == null) input = Create("SAPI.SpMMAudioIn");
            else
            {
                input = Create("SAPI.SpFileStream");
                ((dynamic)input).Open(wave, 0, false);
            }
            sr.AudioInputStream = (dynamic)input;
            context = sr.CreateRecoContext();
            dynamic reco = context;
            reco.EventInterests = 1 | 16 | 32 | 512 | 65536;
            On(7, (Action<int, object, int, object>)((_, _, _, result) => Text(result, true)));
            On(8, (Action<int, object, object>)((_, _, result) => Text(result, false)));
            On(11, (Action<int, object, object>)((_, _, result) => { Release(result); Post(new(SpeechSignal.Missed)); }));
            On(17, (Action<int, object, int>)((_, _, level) => Post(new(SpeechSignal.Volume, Level: Math.Clamp(level, 0, 100)))));
            On(2, (Action<int, object, bool>)((_, _, _) => Post(new(SpeechSignal.End))));
            grammar = reco.CreateGrammar(1);
            ((dynamic)grammar).DictationLoad("", 0);
            ((dynamic)grammar).DictationSetState(1);
            object? rules = null, rule = null, origin = null;
            try
            {
                rules = ((dynamic)grammar).Rules;
                // SPRAF_TopLevel | SPRAF_Dynamic. Prefer a small command grammar
                // without weakening the confidence threshold for free dictation.
                rule = ((dynamic)rules).Add("TaskChoirControl", 33, 17);
                origin = ((dynamic)rule).InitialState;
                string[] phrases = chinese
                    ? ["停下", "停止操作", "我来接管", "停止", "打断", "请回答"]
                    : ["stop", "stop now", "let me take over", "take over", "please answer"];
                foreach (var word in phrases)
                    ((dynamic)origin).AddWordTransition(null, word, " ", 1);
                ((dynamic)rules).Commit();
                ((dynamic)grammar).CmdSetRuleState("TaskChoirControl", 1);
            }
            catch (Exception) { /* Older engines can still provide ordinary dictation. */ }
            finally { Release(origin); Release(rule); Release(rules); }
            sr.State = 1;
        }
        catch
        {
            Dispose();
            throw;
        }
        finally { Release(recognizer); Release(catalog); }
    }
    public void Dispose()
    {
        if (closed) return;
        closed = true;
        receive = null;
        if (engine != null)
            try { ((dynamic)engine).State = 3; } catch (Exception) { }
        if (grammar != null)
            try { ((dynamic)grammar).DictationSetState(0); } catch (Exception) { }
        if (context != null)
            foreach (var (id, handler) in listeners)
                try { ComEventsHelper.Remove(context, Events, id, handler); } catch (Exception) { }
        listeners.Clear();
        Release(grammar); Release(context); Release(engine);
        if (wave != null && input != null)
            try { ((dynamic)input).Close(); } catch (Exception) { }
        Release(input);
        grammar = context = engine = input = null;
    }
}
