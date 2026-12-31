using System.Windows;

namespace LocalSweep;

public partial class FilesPage
{
    internal bool IsReading => active!=null;
}

public partial class MainWindow
{
    private bool AnalysisBlocksChanges()
    {
        if (!FilesView.IsReading) return false;
        MessageBox.Show(this,"空間分析正在讀取檔案。請等候完成，或回到「空間分析」取消後再試。",
            "請先完成空間分析",MessageBoxButton.OK,MessageBoxImage.Information);
        return true;
    }
}
