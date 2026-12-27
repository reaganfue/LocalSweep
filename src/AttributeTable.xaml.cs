using System.Windows.Controls;

namespace LocalSweep;

public partial class AttributeTable : UserControl
{
    private record Field(string Name, string OldValue, string NewValue, bool Changed);

    public AttributeTable() => InitializeComponent();

    public void ShowValues(Candidate? before, Candidate? after, bool? eligible, string reason, bool rescan=false)
    {
        BeforeLabel.Text = rescan ? "上次掃描" : "掃描時";
        AfterLabel.Text = rescan ? "本次觀測" : "本次核對";
        bool both = before!=null && after!=null;
        static string Size(Candidate? item) => item==null ? "—" :
            item.Size<1024 ? Units.Format(item.Size) : $"{Units.Format(item.Size)} ({item.Size:N0} B)";
        Field Time(string label, DateTime? a, DateTime? b)
        {
            bool changed = both && a!=b;
            const string normal = "yyyy/MM/dd HH:mm:ss";
            bool precise = changed && a is DateTime left && b is DateTime right &&
                (Math.Abs(left.Ticks-right.Ticks)<TimeSpan.TicksPerSecond ||
                 left.ToLocalTime().ToString(normal)==right.ToLocalTime().ToString(normal));
            string Format(DateTime? value) => value?.ToLocalTime().ToString(precise ? normal+".fffffff zzz" : normal) ?? "—";
            return new(label,Format(a),Format(b),changed);
        }
        Attributes.ItemsSource = new Field[] {
            new("檔案大小",Size(before),Size(after),both && before!.Size!=after!.Size),
            Time("建立時間",before?.Created,after?.Created),
            Time("最後修改",before?.Modified,after?.Modified),
            new("清理規則",before==null ? "—" : "符合",
                eligible is true ? "符合" : eligible is false ? "不符合" : "無法確認",before!=null && eligible==false)
        };
        string delta = both && before!.Size!=after!.Size
            ? $"{(after.Size>before.Size ? "增加" : "減少")} {Units.Format(Math.Abs(after.Size-before.Size))}。"
            : "";
        Reason.Text = delta + reason + "  時間以本機顯示。";
    }
}
