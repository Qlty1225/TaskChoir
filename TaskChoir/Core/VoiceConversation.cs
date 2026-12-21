using System.IO;
using static TaskChoir.Words;

namespace TaskChoir;

// Each authorization is bounded by one frozen recipient, one still for the
// first question, a wall-clock interval, and a number of attempted calls.
internal sealed class VoiceConversation
{
    private readonly TimeProvider clock;
    private readonly long begin;
    internal Agent Receiver { get; }
    internal string Folder { get; }
    internal ScreenFrame? FirstImage { get; private set; }
    private ScreenPoint? interest;
    internal bool ReadAloud { get; }
    internal int Remaining { get; private set; }
    internal int Limit { get; }
    internal bool Expired => clock.GetElapsedTime(begin) >= TimeSpan.FromMinutes(2);
    internal TimeSpan TimeLeft => TimeSpan.FromMinutes(2) - clock.GetElapsedTime(begin);
    internal bool Chinese { get; }
    internal VoiceConversation(Agent member, string folder, ScreenFrame? frame, bool chinese, int count, bool read, TimeProvider clock,
        ScreenPoint? focus = null)
    {
        if (count is not (1 or 2 or 3)) throw new ArgumentOutOfRangeException(nameof(count));
        if (member.Local || !member.Ready) throw new InvalidOperationException(T("请检查接收方设置。", "Check the member setup."));
        if (frame != null && !ScreenFrame.Supported(member)) throw ScreenFrame.Unsupported();
        if (!member.IsApi && (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder)))
            throw new DirectoryNotFoundException(T("请检查工作目录。", "Check the working folder."));
        Receiver = member with { };
        Folder = folder;
        Remaining = Limit = count;
        Chinese = chinese;
        ReadAloud = read;
        FirstImage = frame;
        interest = focus;
        this.clock = clock;
        begin = clock.GetTimestamp();
    }

    internal static bool IsAsk(SpeechUpdate speech, bool chinese)
    {
        if (speech.Signal != SpeechSignal.Phrase || !speech.Command) return false;
        string words = speech.Text.Trim().TrimEnd('.', '!', '。', '！', '?', '？').Trim();
        return chinese ? words.Replace(" ", "") == "请回答" : words.Equals("please answer", StringComparison.OrdinalIgnoreCase);
    }

    internal DeskProposal Take(Agent selected, string folder, string question, ScreenFrame? attached, DeskReply? prior)
    {
        if (Remaining <= 0 || Expired || Receiver != selected || folder != Folder || FirstImage != attached)
            throw new InvalidOperationException(T("本次对话范围已变化或到期，请重新确认。", "Voice chat changed or expired. Review again."));
        var turn = DeskProposal.Review(Receiver, Folder, question, attached, Limit == Remaining ? null : prior, interest);
        Remaining--;
        FirstImage = null;
        interest = null;
        return turn;
    }
}
