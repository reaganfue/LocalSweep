using System.Windows;

namespace LocalSweep;

public partial class AnalysisPreviewWindow : Window
{
    internal AnalysisPreviewWindow(IndexedFile file,string text,string status)
    {
        InitializeComponent();
        PreviewName.Text=file.Name;
        PreviewPath.Text=file.Path;
        PreviewText.Text=text;
        PreviewStatus.Text=status;
        Viewport.Fit(this);
    }
}
