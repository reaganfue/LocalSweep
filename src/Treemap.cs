using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace LocalSweep;

internal static class Treemap
{
    internal sealed class Entry(Usage item,Brush color)
    {
        public Usage Item {get;}=item;
        public Brush Color {get;}=color;
        internal IndexedFile? Source {get;set;}
        public bool Marked {get;set;}
        public string Info => $"{Item.Kind}  ·  {Item.Volume}";
        public string Arrow => Item is { IsDir:true, Available:true } ? "\uE76C" : "";
        public string Detail => $"{Item.Path}　{Info}　{Item.Share}";
    }

    // Keep the number of live map controls bounded. The adjacent virtualized list has every entry.
    private const int MaxTiles=48;
    private static readonly Brush[] Palette=[
        new SolidColorBrush(Color.FromRgb(42,89,201)), new SolidColorBrush(Color.FromRgb(10,122,119)),
        new SolidColorBrush(Color.FromRgb(104,78,181)), new SolidColorBrush(Color.FromRgb(176,85,34)),
        new SolidColorBrush(Color.FromRgb(39,113,164)), new SolidColorBrush(Color.FromRgb(169,64,98)),
        new SolidColorBrush(Color.FromRgb(61,103,85)), new SolidColorBrush(Color.FromRgb(64,76,156))
    ];

    private sealed record Tile(Button Button,long Size,TextBlock Name,TextBlock Amount);

    internal static Entry[] Populate(Canvas canvas,Usage[] items,RoutedEventHandler click,Action<Entry> locate)
    {
        canvas.Children.Clear();
        var entries=new Entry[items.Length];
        int count=items.Count(item=>item.Size>0);
        int individual=count>MaxTiles ? MaxTiles-1 : count;
        for (int i=0;i<items.Length;i++)
            entries[i]=new Entry(items[i],i<individual ? Palette[i%Palette.Length] : Brushes.SlateGray);
        var tiles=new List<Tile>();
        for (int i=0;i<individual;i++)
        {
            var entry=entries[i];
            var item=entry.Item;
            var tile=CreateTile(canvas,entry,item.Name,item.Size,item.Share,entry.Detail);
            tile.Button.Tag=item;
            tile.Button.Click+=click;
            tiles.Add(tile);
        }
        if (count>individual)
        {
            long rest=items.Skip(individual).Sum(item=>item.Size);
            string title=$"其他 {count-individual:N0} 項";
            var first=entries[individual];
            var tile=CreateTile(canvas,first,title,rest,"",$"{title} · {Units.Format(rest)}，按下後在清單檢視。");
            tile.Button.Click+=(_,_)=>locate(first);
            tiles.Add(tile);
        }
        canvas.Tag=tiles;
        Arrange(canvas);
        return entries;
    }

    private static Tile CreateTile(Canvas canvas,Entry entry,string name,long size,string share,string detail)
    {
        var title=new TextBlock { Text=name, FontWeight=FontWeights.SemiBold, TextTrimming=TextTrimming.CharacterEllipsis };
        var amount=new TextBlock { Text=Units.Format(size)+"   "+share, FontSize=12, Margin=new Thickness(0,3,0,0),
            FontWeight=FontWeights.Normal, TextTrimming=TextTrimming.CharacterEllipsis };
        var button=new Button
        {
            DataContext=entry, Background=entry.Color, Style=(Style)canvas.FindResource("Tile"), ToolTip=detail,
            Content=new StackPanel { Children={ title,amount } }
        };
        AutomationProperties.SetName(button,detail);
        canvas.Children.Add(button);
        return new(button,size,title,amount);
    }

    internal static void Arrange(Canvas canvas)
    {
        if (canvas.Tag is not List<Tile> { Count:>0 } tiles) return;
        // Partition the size-ordered siblings near half their weight along the longer edge.
        void Split(int start,int end,long total,Rect area)
        {
            if (end-start==1)
            {
                var tile=tiles[start];
                var button=tile.Button;
                Canvas.SetLeft(button,area.X);
                Canvas.SetTop(button,area.Y);
                button.Width=area.Width;
                button.Height=area.Height;
                tile.Name.Visibility=area.Width>=57 && area.Height>=29 ? Visibility.Visible : Visibility.Collapsed;
                tile.Amount.Visibility=area.Width>=85 && area.Height>=54 ? Visibility.Visible : Visibility.Collapsed;
                return;
            }
            int cut=start+1;
            long first=tiles[start].Size;
            while (cut<end-1 && Math.Abs(first+tiles[cut].Size-total*.5)<Math.Abs(first-total*.5))
                first+=tiles[cut++].Size;
            var a=area;
            var b=area;
            double ratio=(double)first/total;
            if (area.Width>=area.Height)
            {
                a.Width=area.Width*ratio;
                b.X+=a.Width;
                b.Width=area.Width-a.Width;
            }
            else
            {
                a.Height=area.Height*ratio;
                b.Y+=a.Height;
                b.Height=area.Height-a.Height;
            }
            Split(start,cut,first,a);
            Split(cut,end,total-first,b);
        }
        Split(0,tiles.Count,tiles.Sum(tile=>tile.Size),new Rect(0,0,canvas.ActualWidth,canvas.ActualHeight));
    }
}
