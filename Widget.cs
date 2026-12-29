using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;
using Shape = System.Windows.Shapes.Path;

[assembly: AssemblyTitle("AI Asset Inventory")]
[assembly: AssemblyProduct("AI Asset Inventory")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace AssetInventory
{
    internal sealed class Widget : Window
    {
        const string SignalName = @"Local\AIAssetInventory.Show.v1";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ValueName = "AIAssetInventory";
        static readonly string Exe = Assembly.GetExecutingAssembly().Location;
        static readonly string[] Symbols = {
            "M3,3 H10 V10 H3 Z M14,3 H21 V10 H14 Z M3,14 H10 V21 H3 Z M14,14 H21 V21 H14 Z",
            "M2,5 H22 V19 H2 Z M6,9 L9,12 6,15 M12,15 H17",
            "M8,3 V9 M16,3 V9 M5,9 H19 V12 A7,7 0 0 1 5,12 Z M12,19 V22",
            "M10,2 L12.7,9.3 20,12 12.7,14.7 10,22 7.3,14.7 0,12 7.3,9.3 Z M19,2 V8 M16,5 H22",
            "M9,2 H15 V8 H9 Z M2,16 H8 V22 H2 Z M16,16 H22 V22 H16 Z M12,8 V12 M5,16 V12 H19 V16",
            "M2,3 H9 V9 H2 Z M15,15 H22 V21 H15 Z M9,6 H16 Q22,6 20,10 Q19,12 16,12 H8 Q2,12 4,16 Q5,18 8,18 H15",
            "M12,2 L21,7 V17 L12,22 3,17 V7 Z M3,7 L12,12 21,7 M12,12 V22",
            "M2,5 H9 L12,8 H22 V20 H2 Z M10,12 L7,15 10,18 M14,12 L17,15 14,18",
            "M2,7 L12,2 22,7 12,12 Z M2,12 L12,17 22,12 M2,17 L12,22 22,17",
            "M2,4 H22 V9 H2 Z M5,9 V20 H19 V9 M10,13 H14",
            "M5,2 H14 L20,8 V22 H5 Z M14,2 V8 H20 M9,13 H16 M9,17 H14",
            "M5,5 H19 V19 H5 Z M9,9 H15 V15 H9 Z M9,2 V5 M15,2 V5 M9,19 V22 M15,19 V22 M2,9 H5 M2,15 H5 M19,9 H22 M19,15 H22",
            "M5,4 H19 L22,14 V20 H2 V14 Z M2,14 H22 M6,17 H8 M11,17 H12",
            "M20,10 A8,8 0 1 0 18,18 M20,4 V10 H14",
            "M5,12 H19", "M5,12 H19 M12,5 V19"
        };
        static readonly Brush Ink = ColorBrush("#d8d6dd"), Muted = ColorBrush("#a8a2af"),
            Accent = ColorBrush("#c3b9da"), Hover = ColorBrush("#2b2631"), Open = ColorBrush("#231f29"),
            Line = ColorBrush("#332e38"), Error = ColorBrush("#f0ad97");
        static readonly Dictionary<string,Brush> OwnerColors = new Dictionary<string,Brush> {
            {"Codex",ColorBrush("#7ccdb5")},{"DSH",ColorBrush("#82adf8")},{"T3",ColorBrush("#c0a2ee")},
            {"Comfy",ColorBrush("#dfb67e")},{"通用",ColorBrush("#a6b2bb")}
        };
        readonly HashSet<string> expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly TextBlock count = Label("",12,Muted), total = Label("",13,Ink), status = Label("",12,Muted);
        readonly StackPanel rows = new StackPanel();
        readonly ScrollViewer scroll = new ScrollViewer();
        readonly Border refresh = ButtonBox("重新扫描本机  ·  F5");
        readonly Border fold = ButtonBox("收起或展开  ·  双击标题栏");
        readonly DispatcherTimer tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        readonly RotateTransform spinner = new RotateTransform();
        readonly Forms.NotifyIcon tray = new Forms.NotifyIcon();
        readonly Forms.ContextMenuStrip menu = new Forms.ContextMenuStrip();
        readonly Drawing.Icon trayImage = MakeIcon();
        Inventory latest, running;
        bool closing, collapsed;

        [STAThread]
        static void Main()
        {
            bool created;
            using (var signal = new EventWaitHandle(false, EventResetMode.AutoReset, SignalName, out created))
            {
                if (!created) { signal.Set(); return; }
                var app = new Application();
                var widget = new Widget();
                var wait = ThreadPool.RegisterWaitForSingleObject(signal, delegate {
                    widget.Dispatcher.BeginInvoke(new Action(widget.Reveal));
                }, null, Timeout.Infinite, false);
                try { app.Run(widget); }
                finally { wait.Unregister(null); }
            }
        }
        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr icon);
        static Drawing.Icon MakeIcon()
        {
            using (var bmp = new Drawing.Bitmap(32,32))
            using (var g = Drawing.Graphics.FromImage(bmp))
            using (var pen = new Drawing.Pen(Drawing.Color.FromArgb(211,197,244),2.3f))
            using (var bg = new Drawing.SolidBrush(Drawing.Color.FromArgb(31,26,38)))
            {
                g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.FillEllipse(bg,0,0,32,32);
                g.DrawPolygon(pen,new[]{new Drawing.Point(9,8),new Drawing.Point(23,8),
                    new Drawing.Point(26,18),new Drawing.Point(26,23),new Drawing.Point(6,23),new Drawing.Point(6,18)});
                g.DrawLine(pen,6,17,26,17);
                g.DrawLine(pen,9,20,12,20);
                var h = bmp.GetHicon();
                try { return (Drawing.Icon)Drawing.Icon.FromHandle(h).Clone(); }
                finally { DestroyIcon(h); }
            }
        }
        static Brush ColorBrush(string hex)
        {
            var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
            b.Freeze();
            return b;
        }
        static TextBlock Label(string text, double size, Brush color)
        {
            return new TextBlock { Text=text, FontSize=size, Foreground=color,
                VerticalAlignment=VerticalAlignment.Center, TextTrimming=TextTrimming.CharacterEllipsis };
        }
        static FrameworkElement IconShape(int id, Brush color)
        {
            var path = new Shape { Data=Geometry.Parse(Symbols[id]), Stroke=color,
                StrokeThickness=1.8, StrokeLineJoin=PenLineJoin.Round,
                StrokeStartLineCap=PenLineCap.Round, StrokeEndLineCap=PenLineCap.Round };
            var canvas = new Canvas { Width=24, Height=24 };
            canvas.Children.Add(path);
            return new Viewbox { Width=15,Height=15, Child=canvas, VerticalAlignment=VerticalAlignment.Center };
        }
        static Border ButtonBox(string hint)
        {
            var b = new Border { Background=Brushes.Transparent, CornerRadius=new CornerRadius(6),
                Cursor=Cursors.Hand, ToolTip=hint, Focusable=true };
            b.MouseEnter += delegate { b.Background=Hover; };
            b.MouseLeave += delegate { b.Background=(b.Tag as Brush) ?? Brushes.Transparent; };
            return b;
        }
        static void Click(Border button, Action action)
        {
            button.MouseLeftButtonUp += delegate(object sender,MouseButtonEventArgs e) {
                if (button.IsMouseOver) { e.Handled=true; action(); }
            };
            button.KeyDown += delegate(object sender,KeyEventArgs e) {
                if (e.Key==Key.Space || e.Key==Key.Enter) { e.Handled=true; action(); }
            };
        }
        static void DockInto(DockPanel panel, FrameworkElement el, Dock side, double margin = 0)
        {
            el.Margin = new Thickness(side == Dock.Right ? margin : 0,0,side == Dock.Left ? margin : 0,0);
            DockPanel.SetDock(el,side);
            panel.Children.Add(el);
        }
        static string Size(long n)
        {
            double value = n;
            string[] units = {"B","KiB","MiB","GiB","TiB","PiB"};
            int i=0;
            while (value >= 1024 && i < units.Length-1) { value/=1024; i++; }
            return value.ToString(i==0 ? "0" : "0.00",System.Globalization.CultureInfo.InvariantCulture)+" "+units[i];
        }
        internal Widget()
        {
            Title="AI 资产";
            Width=280; Height=398; WindowStyle=WindowStyle.None; AllowsTransparency=true;
            ResizeMode=ResizeMode.NoResize; ShowInTaskbar=false; Topmost=true;
            Background=Brushes.Transparent;
            FontFamily=new FontFamily("Segoe UI, Microsoft YaHei UI");
            UseLayoutRounding=true;
            TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
            var area=SystemParameters.WorkArea;
            Left=area.Right-Width-24; Top=area.Top+32;

            var shell=new DockPanel();
            var edge=new Border { Background=ColorBrush("#110e12"), CornerRadius=new CornerRadius(16),
                BorderThickness=new Thickness(1), BorderBrush=Line, Padding=new Thickness(11,7,9,9),Child=shell };
            Content=edge;
            edge.MouseEnter+=delegate {edge.BorderBrush=ColorBrush("#514957");};
            edge.MouseLeave+=delegate {edge.BorderBrush=Line;};
            var header = new DockPanel { Height=30, Background=Brushes.Transparent,Cursor=Cursors.SizeAll };
            DockInto(shell,header,Dock.Top);
            fold.Width=26; fold.Height=26; fold.Child=IconShape(14,Accent);
            Click(fold,Toggle);
            DockInto(header,fold,Dock.Right,4);
            DockInto(header,total,Dock.Right,7);
            DockInto(header,IconShape(12,Accent),Dock.Left,6);
            DockInto(header,Label("AI 资产",14,Ink),Dock.Left,5);
            count.TextAlignment=TextAlignment.Right;
            header.Children.Add(count);
            header.ToolTip="拖动移动  ·  双击收起或展开  ·  右键打开菜单";
            header.MouseLeftButtonDown+=delegate(object s,MouseButtonEventArgs e) {
                if (fold.IsMouseOver) return;
                if (e.ClickCount==2) Toggle();
                else if (Mouse.LeftButton==MouseButtonState.Pressed) DragMove();
            };
            var bar=new DockPanel{Height=30};
            refresh.Width=26;refresh.Height=26;
            var arrow=IconShape(13,Accent);
            arrow.RenderTransformOrigin=new Point(.5,.5);arrow.RenderTransform=spinner;refresh.Child=arrow;
            Click(refresh,Scan);
            DockInto(bar,refresh,Dock.Right,2);
            status.Margin=new Thickness(4,0,0,0);
            bar.Children.Add(status);
            DockInto(shell,new Border{Child=bar,BorderBrush=Line,BorderThickness=new Thickness(0,0,0,1)},Dock.Top);

            scroll.VerticalScrollBarVisibility=ScrollBarVisibility.Hidden;
            scroll.HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;
            scroll.Content=rows;
            scroll.PreviewMouseWheel+=delegate(object s,MouseWheelEventArgs e) {
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset-e.Delta*0.6);e.Handled=true;
            };
            var track=new Canvas { Width=3, HorizontalAlignment=HorizontalAlignment.Right, IsHitTestVisible=false };
            var thumb=new Border { Width=3, CornerRadius=new CornerRadius(2),Background=ColorBrush("#514b59") };
            track.Children.Add(thumb);
            scroll.ScrollChanged+=delegate {
                double h=scroll.ViewportHeight;
                thumb.Height=scroll.ScrollableHeight<=0 ? 0 : Math.Max(16,h*h/scroll.ExtentHeight);
                Canvas.SetTop(thumb,(h-thumb.Height)*scroll.VerticalOffset/Math.Max(1,scroll.ScrollableHeight));
            };
            var body=new Grid { Margin=new Thickness(0,4,0,0) };
            rows.Margin=new Thickness(0,0,5,0);
            body.Children.Add(scroll);body.Children.Add(track);shell.Children.Add(body);
            KeyDown+=delegate(object s, KeyEventArgs e) {
                if (e.Key==Key.F5) Scan();
                if (e.Key==Key.Escape) Hide();
                if (e.Key==Key.Home) scroll.ScrollToTop();
                if (e.Key==Key.End) scroll.ScrollToBottom();
                if (e.Key==Key.PageDown) { scroll.PageDown(); e.Handled=true; }
                if (e.Key==Key.PageUp) { scroll.PageUp(); e.Handled=true; }
            };
            InitTray();
            Loaded+=delegate { Scan(); };
            tick.Tick+=delegate { Progress(); };
            Closed+=delegate {
                closing=true;tick.Stop();tray.Visible=false;tray.Dispose();trayImage.Dispose();menu.Dispose();
            };
        }

        void Toggle()
        {
            collapsed=!collapsed;
            Height=collapsed ? 46 : 398;
            ((DockPanel)((Border)Content).Child).Children[1].Visibility=collapsed ? Visibility.Collapsed : Visibility.Visible;
            ((DockPanel)((Border)Content).Child).Children[2].Visibility=collapsed ? Visibility.Collapsed : Visibility.Visible;
            fold.Child=IconShape(collapsed ? 15 : 14,Accent);
            if (!collapsed) KeepVisible();
        }
        void KeepVisible()
        {
            var source=PresentationSource.FromVisual(this);
            if (source==null) return;
            var screen=Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle).WorkingArea;
            var matrix=source.CompositionTarget.TransformFromDevice;
            Point a=matrix.Transform(new Point(screen.Left,screen.Top)), b=matrix.Transform(new Point(screen.Right,screen.Bottom));
            Left=Math.Max(a.X,Math.Min(Left,b.X-Width));
            Top=Math.Max(a.Y,Math.Min(Top,b.Y-Height));
        }
        void Reveal()
        {
            if (!IsVisible) Show();
            KeepVisible(); Activate();
        }
        bool StartsHere()
        {
            try
            {
                using (var key=Registry.CurrentUser.OpenSubKey(RunKey))
                    return key!=null && String.Equals(key.GetValue(ValueName) as string,"\""+Exe+"\"",StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }
        void ChangeStartup()
        {
            try
            {
                bool remove=StartsHere();
                using (var key=Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (remove) key.DeleteValue(ValueName,false);
                    else key.SetValue(ValueName,"\""+Exe+"\"",RegistryValueKind.String);
                }
                if (StartsHere()==remove) throw new InvalidOperationException();
            }
            catch { MessageBox.Show("无法修改当前用户的启动项。请检查系统权限。",Title); }
        }
        void InitTray()
        {
            tray.Icon=trayImage;tray.Text="AI 资产  ·  单击显示或隐藏";
            var show = menu.Items.Add("隐藏小组件",null,delegate { if (IsVisible) Hide(); else Reveal(); });
            var refreshItem=menu.Items.Add("重新扫描",null,delegate { Scan(); });
            var pin=(Forms.ToolStripMenuItem)menu.Items.Add("窗口置顶",null,delegate { Topmost=!Topmost; });
            var startup=(Forms.ToolStripMenuItem)menu.Items.Add("开机自启",null,delegate { ChangeStartup(); });
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("退出",null,delegate { Close(); });
            menu.Opening+=delegate {
                show.Text=IsVisible ? "隐藏小组件" : "显示小组件";
                pin.Checked=Topmost;startup.Checked=StartsHere();refreshItem.Enabled=running==null;
            };
            tray.ContextMenuStrip=menu;
            tray.MouseClick+=delegate(object s,Forms.MouseEventArgs e) {
                if (e.Button==Forms.MouseButtons.Left) { if (IsVisible) Hide(); else Reveal(); }
            };
            MouseRightButtonUp+=delegate(object s,MouseButtonEventArgs e) {
                if (!(e.OriginalSource is TextBox) && !e.Handled) menu.Show(Forms.Cursor.Position);
            };
            tray.Visible=true;
        }
        readonly TextBlock[] preview = new TextBlock[Inventory.Titles.Length];
        void Progress()
        {
            if (running==null) return;
            int[] found=running.Found;
            if (found!=null)
                status.Text="正在扫描  ·  "+Interlocked.Read(ref running.Files).ToString("N0")+" 个文件";
            if (latest!=null) return;
            if (found!=null)
            {
                count.Text=running.Completed+" / "+found.Sum();
                count.ToolTip="已测量的候选项 / 发现的候选项";
            }
            for (int i=0;i<preview.Length;i++)
            {
                if (preview[i]==null)
                {
                    var line=new DockPanel { Height=26, Margin=new Thickness(5,0,6,0) };
                    DockInto(line,IconShape(i,Accent),Dock.Left,7);
                    preview[i]=Label("",12,Muted);
                    DockInto(line,preview[i],Dock.Right,7);
                    line.Children.Add(Label(Inventory.Titles[i],13,Muted));
                    rows.Children.Add(line);
                }
                bool active=running.Active==i;
                preview[i].Foreground=active ? Ink : Muted;
                preview[i].Text=found==null ? "…" : active ? "测量中" : found[i]+" 项";
            }
        }
        async void Scan()
        {
            if (running!=null || closing) return;
            status.Text="正在扫描本机…";status.Foreground=Muted;status.ToolTip=null;
            refresh.IsEnabled=false;
            spinner.BeginAnimation(RotateTransform.AngleProperty,new DoubleAnimation(0,360,TimeSpan.FromMilliseconds(850)) { RepeatBehavior=RepeatBehavior.Forever });
            try
            {
                running=new Inventory();
                Progress();tick.Start();
                var result=await Task.Run(() => running.Run());
                if (closing) return;
                if (result.Errors>0 && result.Items.Count==0 && latest!=null) throw new InvalidOperationException();
                latest=result;
                ShowResults();
            }
            catch (Exception)
            {
                status.Text=latest==null ? "扫描失败，请重试" : "扫描失败  ·  保留上次结果";
                status.Foreground=Error;
            }
            finally
            {
                running=null;tick.Stop();
                spinner.BeginAnimation(RotateTransform.AngleProperty,null);refresh.IsEnabled=true;
            }
        }
        void ShowResults()
        {
            count.Text=latest.Items.Count+" 项";
            count.ToolTip=latest.Items.Count+" 项";
            long bytes=latest.Items.Sum(x=>x.Bytes);
            total.Text=Size(bytes);
            total.ToolTip=bytes.ToString("N0")+" B  ·  去重后的逻辑大小";
            status.Text=latest.Errors==0 ? "更新于 "+latest.Finished.ToString("yyyy-MM-dd HH:mm:ss") :
                "部分未计入  ·  "+latest.Finished.ToString("HH:mm:ss");
            status.Foreground=latest.Errors==0 ? Muted : Error;
            status.ToolTip=String.Format("统计 {0:N0} 个文件，扣除 {1:N0} 个重复硬链接。\n{2:N0} 处访问异常。仅统计可读取的本地文件。",latest.Files,latest.Duplicates,latest.Errors);
            double offset=scroll.VerticalOffset;
            rows.Children.Clear();
            if (latest.Items.Count==0)
            {
                var hint=Label(latest.Errors>0 ? "部分位置无法访问，请重试。" : "在常用位置未发现 AI 资产。",12,Muted);
                hint.Margin=new Thickness(5,7,0,9);rows.Children.Add(hint);
            }
            foreach (var kind in Enumerable.Range(0,Inventory.Titles.Length).OrderByDescending(k=>latest.Items.Where(i=>i.Kind==k).Sum(i=>i.Bytes)))
            {
                var items=latest.Items.Where(i=>i.Kind==kind).OrderByDescending(i=>i.Bytes).ThenBy(i=>i.Name).ToList();
                AddGroup(kind,items);
            }
            scroll.UpdateLayout();scroll.ScrollToVerticalOffset(offset);
        }
        void AddGroup(int kind, List<Asset> items)
        {
            var name=Inventory.Titles[kind];
            var head=ButtonBox(name);
            var line=new DockPanel { Margin=new Thickness(2,0,5,0) };
            var sign=new Border { Width=14 };
            DockInto(line,sign,Dock.Left,4);
            DockInto(line,IconShape(kind,Accent),Dock.Left,5);
            long bytes=items.Sum(x=>x.Bytes);
            var amount=Label(Size(bytes)+(items.Any(i=>i.Partial) ? "*" : ""),12,ColorBrush("#cac6d0"));
            amount.ToolTip=bytes.ToString("N0")+" B";
            DockInto(line,amount,Dock.Right,6);
            var label=Label(name,13.5,Ink);
            var qty=Label(items.Count.ToString(),12,Muted);
            var title = new StackPanel { Orientation=Orientation.Horizontal };
            label.MaxWidth=141;
            qty.Margin=new Thickness(6,0,0,0);
            title.Children.Add(label);title.Children.Add(qty);
            line.Children.Add(title);
            head.Child=line;head.Height=26;rows.Children.Add(head);
            var body=new StackPanel();
            var container=new Border { Margin=new Thickness(9,1,0,1), Padding=new Thickness(5,0,0,0),
                BorderBrush=Line,BorderThickness=new Thickness(1,0,0,0),Child=body };
            rows.Children.Add(container);
            Action sync=delegate {
                bool open=expanded.Contains(name);
                head.Tag=head.Background=open ? Open : Brushes.Transparent;
                sign.Child=IconShape(open ? 14 : 15,Muted);
                container.Visibility=open ? Visibility.Visible : Visibility.Collapsed;
                if (!open || body.Children.Count!=0) return;
                if (items.Count==0)
                {
                    var empty=Label("未发现本地条目",12,Muted);empty.Margin=new Thickness(6,4,0,7);body.Children.Add(empty);
                }
                foreach (var a in items) AddItem(body,a);
            };
            Click(head,delegate { if(!expanded.Add(name)) expanded.Remove(name);sync(); });
            sync();
        }
        void AddItem(StackPanel body,Asset item)
        {
            var head=ButtonBox(item.Name);
            var line=new DockPanel { Margin=new Thickness(3,0,5,0) };
            Brush color;
            if (!OwnerColors.TryGetValue(item.Owner,out color)) color=Muted;
            DockInto(line,IconShape(item.Kind,color),Dock.Left,5);
            var amount=Label(Size(item.Bytes)+(item.Partial ? "*" : ""),12,Muted);
            amount.ToolTip=item.Bytes.ToString("N0")+" B";
            DockInto(line,amount,Dock.Right,5);
            if (!String.IsNullOrEmpty(item.Owner)) DockInto(line,Label(item.Owner,11,color),Dock.Right,4);
            line.Children.Add(Label(item.Name,12,Ink));
            head.Height=28;head.Child=line;
            body.Children.Add(head);
            var details=new Border { Padding=new Thickness(6,3,5,8) };
            body.Children.Add(details);
            Action sync=delegate {
                bool open=expanded.Contains(item.Path);
                details.Visibility=open ? Visibility.Visible : Visibility.Collapsed;
                if (!open || details.Child!=null) return;
                var text = item.Name+"\n"+item.Path+(String.IsNullOrEmpty(item.Note) ? "" : "\n"+item.Note)
                    +(item.Partial ? "\n* 仅计入可访问的文件。" : "");
                var box=new TextBox { Text=text, IsReadOnly=true, Background=Brushes.Transparent, BorderThickness=new Thickness(0),
                    Foreground=Muted, FontSize=12, Padding=new Thickness(0), TextWrapping=TextWrapping.Wrap,
                    SelectionBrush=Accent, IsUndoEnabled=false, IsReadOnlyCaretVisible=false };
                box.PreviewMouseRightButtonUp+=delegate(object s,MouseButtonEventArgs e) {e.Handled=true;};
                details.Child=box;
            };
            Click(head,delegate { if (!expanded.Add(item.Path)) expanded.Remove(item.Path);sync(); });
            sync();
        }
    }
}
