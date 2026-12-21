using System.IO;
using System.Text;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    // Optional Windows component check. Inputs and outputs are explicitly
    // bound to private WAV files, never to a microphone or the speakers.
    private static async Task TestSpeechFiles()
    {
        void Generate(string path, bool zh)
        {
            object file = DesktopDictation.Create("SAPI.SpFileStream");
            object? speaker = null, catalog = null, voice = null, format = null;
            try
            {
                format = DesktopDictation.Create("SAPI.SpAudioFormat");
                ((dynamic)format).Type = 22;
                ((dynamic)file).Format = (dynamic)format;
                ((dynamic)file).Open(path, 3, false);
                speaker = DesktopDictation.Create("SAPI.SpVoice");
                dynamic tts = speaker;
                tts.AudioOutputStream = (dynamic)file;
                catalog = tts.GetVoices(zh ? "Language=804" : "Language=409", "");
                voice = ((dynamic)catalog).Item(0);
                tts.Voice = (dynamic)voice;
                tts.Rate = -1;
                tts.Speak(zh ? "请帮我查看这个文件。明天上午十点召开会议。今天的天气很好。" :
                    "Please check this document. The meeting is at ten tomorrow morning. The weather is very nice today.", 16);
            }
            finally
            {
                DesktopDictation.Release(voice); DesktopDictation.Release(catalog); DesktopDictation.Release(speaker);
                ((dynamic)file).Close();
                DesktopDictation.Release(format); DesktopDictation.Release(file);
            }
        }
        foreach (var zh in new[] { true, false })
        {
            string path = Path.Combine(sandbox, Guid.NewGuid().ToString("N") + ".wav");
            Generate(path, zh);
            Check(new FileInfo(path).Length > 20000 && Encoding.ASCII.GetString(File.ReadAllBytes(path), 0, 4) == "RIFF",
                "synthetic " + (zh ? "Chinese" : "English") + " speech synthesized into a WAV file");
            var transcript = new List<string>();
            int partials = 0, peak = 0, missed = 0;
            var end = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var audio = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using (var voice = new DesktopDictation(path))
            {
                voice.Start(zh, update =>
                {
                    switch (update.Signal)
                    {
                        case SpeechSignal.Volume: peak = Math.Max(peak, update.Level); break;
                        case SpeechSignal.Partial: partials++; break;
                        case SpeechSignal.Phrase:
                            transcript.Add(update.Text);
                            audio.TrySetResult();
                            break;
                        case SpeechSignal.Missed: missed++; break;
                        case SpeechSignal.End: end.TrySetResult(); break;
                    }
                });
                try
                {
                    // Some installed recognizers remain open until Stop even at EOF.
                    await Task.WhenAny(audio.Task, end.Task).WaitAsync(TimeSpan.FromSeconds(25));
                    await Task.WhenAny(end.Task, Task.Delay(1800));
                }
                finally { Console.WriteLine($"Audio peak {peak}, hypotheses {partials}, missed {missed}, final {transcript.Count}"); }
            }
            var recognized = string.Join(" ", transcript);
            Console.WriteLine("Synthetic text: " + recognized);
            Check(!string.IsNullOrWhiteSpace(recognized) && (zh ? recognized.Any(c => c is >= '\u3400' and <= '\u9fff') :
                recognized.Any(char.IsAsciiLetter)), "local recognizer returns text for the chosen language");
            File.Delete(path);
            Check(!File.Exists(path), "releasing the private recognizer frees the test input");
            using (var voice = new DesktopNarration(path))
            {
                var complete = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                voice.Speak(zh ? "停下。停止操作。我来接管。请回答。不要停止操作。今天的天气很好。" :
                    "Take over. Stop. Please answer. Do not stop. The weather is very nice today.", zh, ok => complete.TrySetResult(ok));
                Check(await complete.Task.WaitAsync(TimeSpan.FromSeconds(35)), "asynchronous local narration finishes in a private file");
            }
            var finals = new List<SpeechUpdate>();
            using (var listener = new DesktopDictation(path))
            {
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                listener.Start(zh, signal =>
                {
                    if (signal.Signal != SpeechSignal.Phrase) return;
                    finals.Add(signal);
                    if (finals.Count >= (zh ? 6 : 5)) ready.TrySetResult();
                });
                await Task.WhenAny(ready.Task, Task.Delay(6200));
            }
            Console.WriteLine(string.Join(" | ", finals.Select(signal => (signal.Command ? "CMD " : "TEXT ") + signal.Text)));
            Check(finals.Any(signal => signal.Command && VoiceInput.StopPhrase(signal.Text)),
                "a standalone stop from synthetic speech reaches the dedicated command rule");
            Check(finals.Any(signal => signal.Command && signal.Text.Equals(zh ? "请回答" : "please answer", StringComparison.OrdinalIgnoreCase)),
                "synthetic ask phrase recognized as a command");
            Check(finals.Any(signal => !signal.Command && signal.Text.StartsWith(zh ? "不要" : "do not", StringComparison.OrdinalIgnoreCase)
                && !VoiceInput.StopPhrase(signal.Text)), "negative instruction remains free text");
            File.Delete(path);
        }
    }
}
