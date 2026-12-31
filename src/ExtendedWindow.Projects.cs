using System.Windows;
using System.Windows.Controls;

namespace LocalSweep;

public partial class ExtendedWindow
{
    private bool changingSelection;

    private async Task ScanProjects(string[] paths,ExtendedOptions options,CancellationToken token)
    {
        var (inventory,rows)=await Task.Run(()=>
        {
            var result=ProjectInventory.Read(paths,options,token);
            return (result,result.Groups.SelectMany(group=>group.Items.Select(item=>
                new Line(item,SelectionUpdated,group))).ToArray());
        },token);
        token.ThrowIfCancellationRequested();
        all=rows;
        if(rows.Length!=0)
        {
            ProjectBar.Visibility=Visibility.Visible;
            ProjectGroups.ItemsSource=new object[] {$"全部專案（{inventory.Groups.Length:N0}）　依可選容量由大到小"}
                .Concat(inventory.Groups).ToArray();
            ProjectGroups.SelectedIndex=0;
        }
        ApplyFilter();
        Notice.Text=(rows.Length==0 ? "沒有符合的專案產物，請確認位置與專案標記。" :
            "只計可選產物，保留項目可點選查看原因。")+inventory.Coverage;
    }

    private void GroupChanged(object sender,SelectionChangedEventArgs e)
    {
        if(IsLoaded) ApplyFilter();
    }

    private void RefreshProjects(bool idle)
    {
        var group=ProjectGroups.SelectedItem as ProjectGroup;
        ProjectGroups.IsEnabled=idle;
        ProjectGroups.ToolTip=group?.Path ?? "選擇專案檢視產物，不會自動勾選。";
        SelectProject.IsEnabled=idle && group is {Eligible:>0};
        SelectProject.Content=group!=null && group.Eligible>visible.Count(row=>row.Allowed)
            ? "勾選整組（含隱藏）" : "勾選這組產物";
        SelectProject.ToolTip=group==null ? "請先選擇一個專案。" :
            group.Eligible==0 ? "此專案只有保留項目，請點選查看原因。" :
            "加入此專案全部可選項目，包含篩選隱藏的項目。其他勾選會保留。";
        var picked=all.Where(row=>row.Selected).ToArray();
        bool differentDrives=picked.Select(row=>row.Path[..3]).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any();
        if(differentDrives) Review.IsEnabled=false;
        int hidden=selected-visible.Count(row=>row.Selected);
        string amount;
        try { amount=Units.Format(picked.Sum(row=>row.Size ?? 0)); }
        catch(OverflowException) { amount="合計超出上限，請分批勾選"; Review.IsEnabled=false; }
        Totals.Text=$"顯示 {visible.Length:N0} / {all.Length:N0}　已選 {selected:N0} 項（{amount}）"+
            (hidden==0 ? "" : $"　含隱藏 {hidden:N0} 項")+
            (differentDrives ? "　請分磁碟勾選後再演練。" : "");
    }

    private void SelectionUpdated(bool value)
    {
        selected+=value ? 1 : -1;
        if(!changingSelection) Refresh();
    }

    private void SetSelection(IEnumerable<Line> lines,bool value)
    {
        if(pending!=null) return;
        changingSelection=true;
        try { foreach(var row in lines) row.Selected=value; }
        finally { changingSelection=false; Refresh(); }
    }

    private void SelectProjectClick(object sender,RoutedEventArgs e)
    {
        if(ProjectGroups.SelectedItem is ProjectGroup group)
            SetSelection(all.Where(row=>ReferenceEquals(row.Group,group)),true);
    }
}
