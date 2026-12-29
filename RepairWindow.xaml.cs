global using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Shape = System.Windows.Shapes.Path;

public partial class RepairWindow : Window
{
    readonly HashSet<EngineInstallation> selected = new();
    List<EngineInstallation> rows = new();
    bool filtered, busy, waiting, cancel, closed;
    Geometry? logo;
    static SolidColorBrush C(string value) => new((Color)ColorConverter.ConvertFromString(value));
    static string Ver(EngineInstallation r) => r.Version.Replace("UE_", "");
    public RepairWindow()
    {
        InitializeComponent();
        Icon = BitmapDecoder.Create(new Uri("pack://application:,,,/UEIndex.ico"), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames.OrderByDescending(f => f.PixelWidth).First();
        PreviewKeyDown += (_, e) =>
        {
            if (InfoLayer.IsVisible)
            {
                if (e.Key == Key.Escape)
                {
                    HideInfo();
                    e.Handled = true;
                }
                else if (e.Key == Key.F5 || (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control))
                    e.Handled = true;
                return;
            }
            if (menuOpen || busy)
                return;
            if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control)
            {
                Folder.Focus();
                Folder.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.F5)
            {
                e.Handled = true;
                Scan(this, e);
            }
        };
        SourceInitialized += (_, _) => ApplyCorners();
        StateChanged += (_, _) => ApplyCorners();
        Height = Math.Min(1000, SystemParameters.WorkArea.Height - 42);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 28);
        StateChanged += (_, _) => Max.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        Closed += (_, _) => closed = true;
        var home = AppContext.BaseDirectory;
        var portable = Path.Combine(Path.GetPathRoot(home) ?? home, "Epic Games");
        Folder.Text = Directory.Exists(Path.Combine(home, "Engine", "Build")) || Path.GetFileName(Path.TrimEndingDirectorySeparator(home)).Equals("Epic Games", StringComparison.OrdinalIgnoreCase)
         ? home : Directory.Exists(portable) ? portable : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Epic Games");
        Folder.Text = LastFolder() ?? Folder.Text;
        Folder.TextChanged += (_, _) => { selected.Clear(); rows.Clear(); Render(); Empty.Text = "按回车或点击扫描目录"; };
        Folder.KeyDown += async (_, e) => { if (e.Key == Key.Enter) await Run(false); };
        Loaded += async (_, _) => { await Run(false); timer.Tick += async (_, _) => await RefreshQueue(); timer.Start(); };
        Closed += (_, _) => timer.Stop();
        SizeChanged += (_, _) => { var pad = ActualWidth < 790 ? 24 : 48; Body.Margin = new(pad, 39, pad - 22, 20); Tools.Width = Math.Min(388, Math.Max(280, ActualWidth - 350)); };
    }
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);
    void ApplyCorners()
    {
        if (WindowState == WindowState.Minimized || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            return;
        const int CornerPreference = 33;
        int preference = WindowState == WindowState.Maximized ? 1 : 2;
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
            DwmSetWindowAttribute(hwnd, CornerPreference, ref preference, sizeof(int));
    }
    void Minimize(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Maximize(object s, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void ExitWindow(object s, RoutedEventArgs e) => Close();
    void Toggle(object s, RoutedEventArgs e)
    {
        if (!filtered)
        {
            filtered = true;
            Render();
        }
    }
    async void Scan(object s, RoutedEventArgs e) => await Run(false);
    async void Browse(object s, RoutedEventArgs e)
    {
        var d = new OpenFolderDialog { Title = "选择 UE 安装目录或上级文件夹", InitialDirectory = Directory.Exists(Folder.Text) ? Folder.Text : null };
        if (d.ShowDialog(this) == true)
        {
            Folder.Text = d.FolderName;
            await Run(false);
        }
    }
    async void Repair(object s, RoutedEventArgs e)
    {
        if (waiting)
        {
            cancel = true;
            return;
        }
        await Run(true);
    }
    void SummaryText()
    {
        Summary.Text = $"可修复 {rows.Count(r => r.Entry != null)} 项        已选 {selected.Count} 项";
        Hint.Text = selected.Count == 0 ? "已登记和安装中的版本会自动跳过。" : "索引将自动备份。点击修复后请退出 Epic。";
        Fix.IsEnabled = !busy && selected.Count > 0;
    }
    static readonly string LastFolderFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "UnrealEngineRelinker", "last-folder.txt");

    static string? LastFolder()
    {
        try
        {
            if (!File.Exists(LastFolderFile)) return null;
            var folder = File.ReadAllText(LastFolderFile).Trim();
            return Path.IsPathFullyQualified(folder) ? folder : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    static void RememberFolder(string folder)
    {
        try
        {
            var path = Path.GetFullPath(folder);
            if (LastFolder() == path) return;
            Directory.CreateDirectory(Path.GetDirectoryName(LastFolderFile)!);
            File.WriteAllText(LastFolderFile, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // 保存偏好失败不应中断扫描或修复。
            System.Diagnostics.Debug.WriteLine(ex.Message);
        }
    }

    void LoadLogo()
    {
        logo = null;
        foreach (var row in rows)
            try
            {
                var p = Path.Combine(row.Folder, "Engine/Content/Slate/Starship/Common/unreal-small.svg");
                if (!File.Exists(p) || new FileInfo(p).Length > 64000)
                    continue;
                var d = Regex.Match(File.ReadAllText(p), "<path d=\"([Mm0-9., CcLlZzHhVvQqSsTtEe+-]{1,12000})\"").Groups[1].Value;
                if (d.Length < 20)
                    continue;
                logo = Geometry.Parse(d);
                logo.Freeze();
                LoadLocalIcons(Path.GetDirectoryName(p)!);
                break;
            }
            catch { logo = null; }
    }
    void LoadLocalIcons(string folder)
    {
        try
        {
            Geometry Parse(string file)
            {
                var src = Path.Combine(folder, file);
                if (new FileInfo(src).Length > 32000)
                    throw new InvalidDataException();
                var paths = Regex.Matches(File.ReadAllText(src), "<path [^>]*?\\bd=\"([Mm0-9., CcLlZzHhVvQqSsTtEe+-]{1,12000})\"");
                var g = new GeometryGroup();
                foreach (Match match in paths)
                    g.Children.Add(Geometry.Parse(match.Groups[1].Value));
                if (g.Children.Count == 0)
                    throw new InvalidDataException();
                g.Freeze();
                return g;
            }
            BrowseIcon.Content = new Shape { Width = 16, Height = 13, Fill = C("#F3F3F4"), Data = Parse("folder-open.svg"), Stretch = Stretch.Uniform };
            var refresh = new Shape { Width = 13, Height = 13, Stroke = Brushes.White, Data = Parse("refresh.svg"), Stretch = Stretch.Uniform, StrokeThickness = 1.4, StrokeLineJoin = PenLineJoin.Round, Margin = new(0, 0, 7, 0) };
            ScanGroup.Children.RemoveAt(0);
            ScanGroup.Children.Insert(0, refresh);
        }
        catch (IOException) { }
        catch (Exception) { }
    }
    bool ascending, paths;
    readonly System.Windows.Threading.DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(4) };
    string stamp = "";
    bool menuOpen;
    void Scrolled(object sender, ScrollChangedEventArgs e)
    {
        if (Pinned != null)
        {
            Pinned.Y = Math.Max(0, Scroll.VerticalOffset - Intro.ActualHeight);
            Columns.Background = Brushes.Transparent;
            HeaderShade.Visibility = Pinned.Y > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }
    void SortRows(object sender, RoutedEventArgs e)
    {
        ascending = !ascending;
        Render(true);
    }
    void AllRows(object sender, RoutedEventArgs e)
    {
        if (filtered)
        {
            filtered = false;
            Render();
        }
    }
    void Menu(Button target, params (string title, Action action)[] options)
    {
        var content = new StackPanel();
        KeyboardNavigation.SetTabNavigation(content, KeyboardNavigationMode.Cycle);
        var pop = new System.Windows.Controls.Primitives.Popup { PlacementTarget = target, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, HorizontalOffset = target.ActualWidth - 194, VerticalOffset = 5, PopupAnimation = System.Windows.Controls.Primitives.PopupAnimation.Fade };
        pop.Child = new Border { CornerRadius = new(9), BorderThickness = new(1), BorderBrush = C("#444449"), Background = C("#252529"), Padding = new(5), Child = content, Width = 194 };
        foreach (var opt in options)
        {
            var item = new StackPanel { Orientation = Orientation.Horizontal, Width = 154 };
            string glyph = opt.title switch
            {
                "打开安装目录" => "\uE838",
                "复制安装路径" => "\uE8C8",
                "查看索引信息" => "\uE946",
                "全选可修复版本" => "\uE8B3",
                "清除选择" => "\uE711",
                _ => opt.title.Contains("路径") ? "\uE7B3" : "\uE8CB"
            };
            item.Children.Add(new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 14, Width = 26, Foreground = C("#BEBEC4"), VerticalAlignment = VerticalAlignment.Center });
            item.Children.Add(new TextBlock { Text = opt.title, VerticalAlignment = VerticalAlignment.Center });
            var b = new Button { Background = Brushes.Transparent, Content = item, Height = 36, FontSize = 13, FontFamily = FontFamily, Style = (Style)FindResource(typeof(Button)) };
            b.Click += (_, _) => { pop.IsOpen = false; Safe(opt.action); };
            content.Children.Add(b);
        }
        pop.Closed += (_, _) => menuOpen = false;
        menuOpen = true;
        pop.IsOpen = true;
        pop.Child.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                pop.IsOpen = false;
                target.Focus();
                e.Handled = true;
            }
            if (e.Key == Key.Down || e.Key == Key.Up)
            {
                var index = content.Children.IndexOf(Keyboard.FocusedElement as UIElement);
                content.Children[(index + (e.Key == Key.Down ? 1 : -1) + content.Children.Count) % content.Children.Count].Focus();
                e.Handled = true;
            }
        };
        ((Button)content.Children[0]).Focus();
    }
    Button? lastInfoButton;
    void ShowInfo(EngineInstallation row, Button? origin)
    {
        lastInfoButton = origin;
        InfoName.Text = "Unreal Engine " + Ver(row);
        InfoState.Text = row.Status;
        InfoState.ToolTip = row.Status;
        InfoDir.Text = row.Folder;
        InfoFile.Text = EpicLauncherIndexRepair.Index;
        CopyStatus.Text = "";
        InfoLayer.Visibility = Visibility.Visible;
        Workspace.IsHitTestVisible = false;
        InfoDone.Focus();
    }
    void HideInfo()
    {
        InfoLayer.Visibility = Visibility.Collapsed;
        Workspace.IsHitTestVisible = true;
        lastInfoButton?.Focus();
        lastInfoButton = null;
    }
    void Dismiss(object sender, RoutedEventArgs e) => HideInfo();
    void Backdrop(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        HideInfo();
    }
    void CopyInfo(string path, string label)
    {
        try
        {
            Clipboard.SetText(path);
            CopyStatus.Text = label + "已复制";
        }
        catch (System.Runtime.InteropServices.ExternalException) { CopyStatus.Text = "剪贴板正忙，请重试"; }
    }
    void CopyFolder(object sender, RoutedEventArgs e) => CopyInfo(InfoDir.Text, "安装路径");
    void CopyIndex(object sender, RoutedEventArgs e) => CopyInfo(InfoFile.Text, "索引路径");
    void Safe(Action a)
    {
        try
        {
            a();
        }
        catch (Exception ex) { Hint.Text = ex.Message; Hint.ToolTip = ex.Message; }
    }
    void Settings(object sender, RoutedEventArgs e)
    {
        Menu(Prefs, (paths ? "隐藏安装路径" : "显示安装路径", () => { paths = !paths; Render(true); }
        ),
         (ascending ? "按版本从高到低" : "按版本从低到高", () => SortRows(Prefs, e)),
         ("全选可修复版本", () => { foreach (var r in rows.Where(r => r.Entry != null)) selected.Add(r); Render(true); }
        ),
         ("清除选择", () => { selected.Clear(); Render(true); }
        ));
    }
    static string QueueFile => Path.Combine(EpicLauncherIndexRepair.Data, "download", "queue.json");
    static string Stamp() => File.GetLastWriteTimeUtc(QueueFile).Ticks + "-" + File.GetLastWriteTimeUtc(EpicLauncherIndexRepair.Index).Ticks;
    static Dictionary<string, string> QueueStates()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(QueueFile))
            return result;
        var doc = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(QueueFile));
        if (doc?["operations"] is System.Text.Json.Nodes.JsonArray ops)
            foreach (var op in ops)
            {
                if (op?["app_id"]?["appName"]?.ToString().StartsWith("UE_") != true || op["dir"]?.ToString() is not string dir)
                    continue;
                result[Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir))] = op["state"]?.ToString() switch
                {
                    "Active" => EpicLauncherIndexRepair.Running ? "正在下载" : "等待继续",
                    "Queued" => "已排队",
                    "Paused" => "已暂停",
                    _ => "安装未完成"
                };
            }
        return result;
    }
    static List<EngineInstallation> ScanWithDownloadStates(string root, byte[] raw)
    {
        var q = QueueStates();
        var found = EpicLauncherIndexRepair.ScanInstallations(root, raw);
        return found.Select(r => q.TryGetValue(r.Folder, out var state) ? new EngineInstallation(Path.GetFileName(r.Folder).StartsWith("UE_") ? Path.GetFileName(r.Folder) : r.Version, r.Folder, state) : r).ToList();
    }
    async Task RefreshQueue()
    {
        if (busy || closed || InfoLayer.Visibility == Visibility.Visible || menuOpen || rows.Count == 0 || Folder.IsKeyboardFocusWithin)
            return;
        try
        {
            var next = Stamp();
            if (next == stamp)
                return;
            var root = Folder.Text.Trim().Trim('"');
            var before = rows;
            var fresh = await Task.Run(() => ScanWithDownloadStates(root, File.ReadAllBytes(EpicLauncherIndexRepair.Index)));
            if (busy || closed || InfoLayer.Visibility == Visibility.Visible || menuOpen || rows != before || before.Count == 0)
                return;
            stamp = next;
            if (fresh.Select(r => (r.Version, r.Status, r.Folder)).SequenceEqual(before.Select(r => (r.Version, r.Status, r.Folder))))
                return;
            var keys = selected.Select(r => r.Folder).ToHashSet();
            rows = fresh;
            selected.Clear();
            foreach (var r in rows.Where(r => r.Entry != null && keys.Contains(r.Folder)))
                selected.Add(r);
            Render(true);
        }
        catch (IOException) { }
        catch (Exception) { stamp = ""; }
    }
    static void OpenDir(EngineInstallation row)
    {
        if (!Directory.Exists(row.Folder))
            throw new IOException("目录已移除，请重新扫描");
        var pi = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = false };
        pi.ArgumentList.Add(row.Folder);
        System.Diagnostics.Process.Start(pi)?.Dispose();
    }
    void Launch(EngineInstallation r)
    {
        if (QueueStates().ContainsKey(r.Folder) || !EpicLauncherIndexRepair.ReadInstallationIndex(File.ReadAllBytes(EpicLauncherIndexRepair.Index)).Values.Any(e => e["complete"]?.GetValue<bool>() == true && e["artifactId"]?.ToString().StartsWith("UE_") == true && string.Equals(e["dir"]?.ToString(), r.Folder, StringComparison.OrdinalIgnoreCase)))
            throw new Exception("引擎状态已变化，请重新扫描。");
        var exe = Path.Combine(r.Folder, "Engine", "Binaries", "Win64", "UnrealEditor.exe");
        if (!File.Exists(exe))
            throw new IOException("找不到编辑器");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { WorkingDirectory = Path.GetDirectoryName(exe)!, UseShellExecute = false })?.Dispose();
        Hint.Text = "正在启动 Unreal Engine " + Ver(r);
    }
    void Render(bool keep = false)
    {
        Count.Text = rows.Count == 0 ? "" : $"{rows.Count} 个版本";
        foreach (var b in new[] { All, Filter })
        {
            bool on = (b == Filter) == filtered;
            b.Background = on ? C("#39393E") : Brushes.Transparent;
            b.Foreground = on ? Brushes.White : C("#ACACB1");
        }
        AscMark.Opacity = ascending ? 1 : .62;
        DescMark.Opacity = ascending ? .62 : 1;
        Sort.ToolTip = ascending ? "当前从低到高，点击改为降序" : "当前从高到低，点击改为升序";
        Rows.Children.Clear();
        if (!keep)
            Scroll.ScrollToTop();
        var items = rows.Where(r => !filtered || r.Entry != null).OrderByDescending(r => Version.TryParse(Ver(r), out var n) ? n : null);
        var view = (ascending ? items.Reverse() : items).ToArray();
        Empty.Text = view.Length > 0 ? "" : filtered ? "没有可修复的版本" : "未找到 UE 版本，请检查目录";
        for (int i = 0; i < view.Length; i++)
        {
            var row = view[i];
            bool ok = row.Status == "已登记", can = row.Entry != null, down = row.Status is "正在下载" or "已排队" or "已暂停" or "等待继续";
            var grid = new Grid();
            foreach (int width in new[] { 512, 488 })
                grid.ColumnDefinitions.Add(new()
                {
                    Width = new GridLength(width, GridUnitType.Star)
                });
            var wrap = new Border { Background = C("#19191D"), Margin = new(0, 0, 0, 2), CornerRadius = new(i == 0 ? 12 : 0, i == 0 ? 12 : 0, i == view.Length - 1 ? 12 : 0, i == view.Length - 1 ? 12 : 0), Height = 68, Child = grid };
            void Add(UIElement child, int col)
            {
                Grid.SetColumn(child, col);
                grid.Children.Add(child);
            }
            TextBlock Text(string t, string color) => new()
            {
                Text = t,
                Foreground = C(color),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            var icon = new Border { Width = 27, Height = 27, Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(19, 0, 0, 0), CornerRadius = new(14) };
            icon.Child = logo != null ? new Shape { Data = logo, Width = 15.5, Height = 15.5, Fill = C("#17171B"), Stretch = Stretch.Fill } : new TextBlock { Text = "U", Foreground = Brushes.Black, FontSize = 18, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            Add(icon, 0);
            var names = new StackPanel { Margin = new(60, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = row.Folder };
            var title = Text("Unreal Engine " + Ver(row), "#FAFAFB");
            title.FontWeight = FontWeights.SemiBold;
            title.FontSize = 14.8;
            title.FontFamily = new FontFamily("Segoe UI Variable Text,Segoe UI");
            System.Windows.Documents.Typography.SetNumeralAlignment(title, FontNumeralAlignment.Tabular);
            names.Children.Add(title);
            if (paths || can || (!ok && !down))
            {
                var path = Text(row.Folder, "#AAAAAE");
                path.FontSize = 12.5;
                path.Margin = new Thickness(0, 1, 0, 0);
                names.Children.Add(path);
            }
            Add(names, 0);
            var group = new DockPanel { LastChildFill = true, Margin = new(0, 0, 16, 0) };
            Add(group, 1);
            var more = new Button { Width = 32, Height = 32, Padding = new(0), ToolTip = "Unreal Engine " + Ver(row) + " 的更多选项", Content = new Shape { Data = Geometry.Parse("M0,2 A1.7,1.7 0 1 0 3.4,2 A1.7,1.7 0 1 0 0,2 M6,2 A1.7,1.7 0 1 0 9.4,2 A1.7,1.7 0 1 0 6,2 M12,2 A1.7,1.7 0 1 0 15.4,2 A1.7,1.7 0 1 0 12,2"), Fill = Brushes.White } };
            System.Windows.Automation.AutomationProperties.SetName(more, "Unreal Engine " + Ver(row) + " 的更多选项");
            more.Click += (_, _) => Menu(more, ("打开安装目录", () => OpenDir(row)), ("复制安装路径", () => { Clipboard.SetText(row.Folder); Hint.Text = "已复制安装路径"; }), ("查看索引信息", () => ShowInfo(row, more)));
            DockPanel.SetDock(more, Dock.Right);
            group.Children.Add(more);
            if (ok || can)
            {
                var primary = new Button { Content = ok ? "启动" : "修复", Width = 92.67, Height = 32, Margin = new(6, 0, 8, 0), Background = C("#26BBFF"), Foreground = C("#101014"), Padding = new(0), FontSize = 12, ToolTip = ok ? "启动本地编辑器" : "仅修复这个版本" };
                primary.Click += async (_, _) => { if (ok) Safe(() => Launch(row)); else await Run(true, row); };
                DockPanel.SetDock(primary, Dock.Right);
                group.Children.Add(primary);
            }
            var statusBar = new DockPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 6, 0) };
            if (down)
            {
                var ring = new Grid { Width = 24, Height = 24, Margin = new(0, 0, 8, 0) };
                ring.Children.Add(new System.Windows.Shapes.Ellipse { Stroke = C("#39393F"), StrokeThickness = 2 });
                var rot = new RotateTransform(0, 12, 12);
                ring.Children.Add(new Shape { Data = Geometry.Parse(row.Status == "正在下载" ? "M12 1 A11 11 0 1 1 1 12" : "M12 1 A11 11 0 0 1 22 9"), Stroke = C("#26BBFF"), StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, RenderTransform = rot });
                if (row.Status == "正在下载")
                    rot.BeginAnimation(RotateTransform.AngleProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.2)) { RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever });
                statusBar.Children.Add(ring);
            }
            if (can)
            {
                var cb = new CheckBox { IsChecked = selected.Contains(row), Margin = new(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "加入批量修复" };
                cb.Checked += (_, _) => { selected.Add(row); SummaryText(); };
                cb.Unchecked += (_, _) => { selected.Remove(row); SummaryText(); };
                statusBar.Children.Add(cb);
                names.Cursor = Cursors.Hand;
                names.MouseLeftButtonUp += (_, _) => cb.IsChecked = !cb.IsChecked;
            }
            var status = Text(ok ? "" : row.Status, can ? "#26BBFF" : down ? "#ADADB2" : "#E7B761");
            status.ToolTip = row.Status;
            statusBar.Children.Add(status);
            group.Children.Add(statusBar);
            wrap.MouseEnter += (_, _) => wrap.Background = C("#232327");
            wrap.MouseLeave += (_, _) => wrap.Background = C("#19191D");
            Rows.Children.Add(wrap);
        }
        SummaryText();
    }
    async Task Run(bool write, EngineInstallation? only = null)
    {
        if (busy)
            return;
        var targets = only == null ? selected : new HashSet<EngineInstallation> { only };
        busy = true;
        All.IsEnabled = Sort.IsEnabled = Prefs.IsEnabled = Tools.IsEnabled = Rows.IsEnabled = Filter.IsEnabled = Fix.IsEnabled = false;
        try
        {
            var root = Folder.Text.Trim().Trim('"');
            if (!Directory.Exists(root))
                throw new Exception("目录不可用，请连接移动硬盘后重新扫描，或选择其他目录。");
            if (write && EpicLauncherIndexRepair.Running)
            {
                waiting = true;
                cancel = false;
                Fix.Content = "取消等待";
                Fix.IsEnabled = true;
                Summary.Text = "等待 Epic 退出";
                Hint.Text = "请从托盘退出 Epic，随后会自动复核并修复。关闭窗口可取消。";
                while (EpicLauncherIndexRepair.Running && !cancel && !closed)
                    await Task.Delay(600);
                if (!cancel)
                    await Task.Delay(700);
                waiting = false;
                Fix.IsEnabled = false;
                if (cancel || closed)
                {
                    SummaryText();
                    return;
                }
            }
            Hint.ToolTip = null;
            Summary.Text = "正在核对安装清单…";
            Hint.Text = "扫描不会修改引擎文件或安装索引。";
            Fix.Content = "一键修复";
            byte[] raw = File.ReadAllBytes(EpicLauncherIndexRepair.Index);
            stamp = Stamp();
            var found = await Task.Run(() => ScanWithDownloadStates(root, raw));
            if (closed)
                return;
            string? backup = null;
            if (write)
            {
                var verified = found.Where(r => r.Entry != null && targets.Any(s => s.Folder == r.Folder && System.Text.Json.Nodes.JsonNode.DeepEquals(s.Entry, r.Entry))).ToList();
                if (verified.Count == 0 || verified.Count != targets.Count)
                    throw new Exception("安装状态已变化，请重新扫描。");
                backup = EpicLauncherIndexRepair.RepairInstallationIndex(EpicLauncherIndexRepair.Index, raw, verified);
                found = await Task.Run(() => ScanWithDownloadStates(root, File.ReadAllBytes(EpicLauncherIndexRepair.Index)));
                if (closed)
                    return;
            }
            if (found.Count > 0) RememberFolder(root);
            rows = found;
            selected.Clear();
            foreach (var r in rows)
                if (r.Entry != null)
                    selected.Add(r);
            filtered = false;
            LoadLogo();
            Render();
            if (backup != null)
            {
                Summary.Text = "修复完成，重新打开 Epic 即可读取";
                Hint.Text = "备份文件  " + Path.GetFileName(backup);
                Hint.ToolTip = backup;
            }
        }
        catch (Exception ex)
        {
            Summary.Text = "操作未完成";
            Hint.Text = ex.Message;
            Hint.ToolTip = ex.Message;
            selected.Clear();
            Rows.Children.Clear();
            Count.Text = "";
            Empty.Text = "请检查目录及 Epic 安装索引，再重新扫描。";
            rows.Clear();
        }
        finally { waiting = false; busy = false; All.IsEnabled = Sort.IsEnabled = Prefs.IsEnabled = Tools.IsEnabled = Rows.IsEnabled = Filter.IsEnabled = true; Fix.IsEnabled = selected.Count > 0; Fix.Content = "一键修复"; }
    }

    [STAThread]
    public static void Main(string[] args)
    {
        var app = new Application();
        var w = new RepairWindow();

        app.Run(w);
    }
}
