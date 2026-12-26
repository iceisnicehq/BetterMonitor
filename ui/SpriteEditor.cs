using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace BetterMonitor
{
    internal sealed partial class PluginOptions
    {
        private RadioButton _sheetMode;
        private TextBox _sheetPath;
        private ComboBox _columns, _rows;
        private readonly ComboBox[] _rowChoices = new ComboBox[5], _counts = new ComboBox[5];
        private readonly Image[] _samples = new Image[5];
        private TextBlock _sheetStatus;
        private readonly DispatcherTimer _sheetDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        private readonly DispatcherTimer _sheetPlayer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        private readonly Stopwatch _sheetClock = new Stopwatch();
        private BitmapSource[] _cells;
        private bool _changingGrid, _loadingSheet, _retrySheet;
        private int _sheetRevision;

        private static ComboBox Selector(string name)
        {
            var box = new ComboBox { MinWidth = 62, MaxDropDownHeight = 210, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0), Padding = new Thickness(5, 3, 5, 3), Foreground = BrushOf("#F8F8F9") };
            System.Windows.Automation.AutomationProperties.SetName(box, name);
            return box;
        }

        private static void Choices(ComboBox box, int total, int selected, string zero)
        {
            box.Items.Clear();
            if (zero != null) box.Items.Add(zero);
            for (int n = 1; n <= total; n++) box.Items.Add(n);
            box.SelectedIndex = selected > total ? 0 : Math.Max(0, selected - (zero == null ? 1 : 0));
        }

        private void AddSheetEditor(Panel options, StackPanel single)
        {
            var modes = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
            var regular = new RadioButton { Content = "Image, clip or pack", Foreground = Foreground, IsChecked = !_draft.UseSpriteSheet };
            _sheetMode = new RadioButton { Content = "Sprite sheet", Foreground = Foreground, Margin = new Thickness(5, 0, 0, 0), IsChecked = _draft.UseSpriteSheet };
            modes.Children.Add(regular); modes.Children.Add(_sheetMode);
            options.Children.Add(modes);
            options.Children.Add(single);
            var sheet = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            options.Children.Add(sheet);
            single.Visibility = _draft.UseSpriteSheet ? Visibility.Collapsed : Visibility.Visible;
            sheet.Visibility = _draft.UseSpriteSheet ? Visibility.Visible : Visibility.Collapsed;
            var layout = _draft.Sheet;
            _sheetPath = AddIconPath(sheet, "Sprite sheet", layout.Path, "Remove sheet", true);
            var shape = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 6) };
            _columns = Selector("Sheet columns"); _rows = Selector("Sheet rows");
            Choices(_columns, 60, layout.Columns, null); Choices(_rows, 60, layout.Rows, null);
            foreach (var box in new[] { _columns, _rows }) {
                var caption = Label(box == _columns ? "Columns" : "Rows", 12, true);
                caption.Margin = new Thickness(0, 0, 8, 0); caption.VerticalAlignment = VerticalAlignment.Center;
                shape.Children.Add(caption); shape.Children.Add(box);
            }
            sheet.Children.Add(shape);
            sheet.Children.Add(Label("Count rows from the top. Frames play left to right. Choose fewer frames to skip empty cells at the end.", 12, false));
            var grid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            foreach (int width in new[] { 0, 124, 99, 56 })
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(width) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            string[] headings = { "State", "Row", "Frames", "Preview" };
            for (int c = 0; c < headings.Length; c++) {
                var title = Label(headings[c], 11, false);
                Grid.SetColumn(title, c); grid.Children.Add(title);
            }
            string[] hints = { "No agents running", "One or more agents running", "Waiting for activity data",
                "Two seconds after the last agent stops", "The last icon reload failed" };
            for (int i = 0; i < IconSource.States.Length; i++) {
                string state = IconSource.States[i];
                string name = Char.ToUpperInvariant(state[0]) + state.Substring(1);
                var title = Label(name, 12, true); title.Margin = new Thickness(0); title.VerticalAlignment = VerticalAlignment.Center;
                title.ToolTip = hints[i];
                var row = _rowChoices[i] = Selector(name + " row");
                var count = _counts[i] = Selector(name + " frames");
                Choices(row, layout.Rows, layout.StateRows[i], i == 0 ? null : "Use idle");
                Choices(count, layout.Columns, layout.FrameCounts[i], "All");
                count.IsEnabled = i == 0 || row.SelectedIndex > 0;
                var image = _samples[i] = new Image { Width = 36, Height = 36, Stretch = Stretch.Uniform };
                var tile = new Border { Width = 42, Height = 42, CornerRadius = new CornerRadius(7),
                    Background = BrushOf("#101014"), Child = image };
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48) });
                int col = 0;
                foreach (var child in new FrameworkElement[] { title, row, count, tile }) {
                    Grid.SetColumn(child, col++); Grid.SetRow(child, i + 1); grid.Children.Add(child);
                }
                row.SelectionChanged += delegate { if (!_changingGrid) { count.IsEnabled = row == _rowChoices[0] || row.SelectedIndex > 0; ShowCells(); } };
                count.SelectionChanged += delegate { if (!_changingGrid) ShowCells(); };
            }
            sheet.Children.Add(grid);
            _sheetStatus = Label("", 12, false); sheet.Children.Add(_sheetStatus);
            _sheetPath.TextChanged += delegate { QueueSheet(); };
            _columns.SelectionChanged += ChangeGrid; _rows.SelectionChanged += ChangeGrid;
            _sheetDelay.Tick += delegate { _sheetDelay.Stop(); LoadSheet(); };
            _sheetPlayer.Tick += delegate { ShowCells(); };
            _sheetMode.Checked += delegate {
                _previewTimer.Stop(); _previewVersion++;
                single.Visibility = Visibility.Collapsed; sheet.Visibility = Visibility.Visible; QueueSheet();
            };
            regular.Checked += delegate {
                StopSheet(); sheet.Visibility = Visibility.Collapsed; single.Visibility = Visibility.Visible; QueuePreview();
            };
            _iconToggle.Unchecked += delegate { StopSheet(); };
            Closed += delegate { StopSheet(); };
        }

        private void ChangeGrid(object sender, SelectionChangedEventArgs args)
        {
            _changingGrid = true;
            for (int i = 0; i < _rowChoices.Length; ++i) {
                var row = _rowChoices[i]; var count = _counts[i];
                if (sender == _rows)
                    Choices(row, _rows.SelectedIndex + 1, row.SelectedIndex + (i == 0 ? 1 : 0), i == 0 ? null : "Use idle");
                else Choices(count, _columns.SelectedIndex + 1, count.SelectedIndex, "All");
                count.IsEnabled = i == 0 || row.SelectedIndex > 0;
            }
            _changingGrid = false;
            QueueSheet();
        }

        private void ReadSheetOptions()
        {
            _draft.UseSpriteSheet = _sheetMode.IsChecked == true;
            var sheet = _draft.Sheet;
            sheet.Path = _sheetPath.Text.Trim();
            sheet.Columns = _columns.SelectedIndex + 1; sheet.Rows = _rows.SelectedIndex + 1;
            for (int i = 0; i < _rowChoices.Length; i++) {
                sheet.StateRows[i] = _rowChoices[i].SelectedIndex + (i == 0 ? 1 : 0);
                sheet.FrameCounts[i] = _counts[i].SelectedIndex;
            }
        }

        private void StopSheet()
        {
            _sheetRevision++; _retrySheet = false;
            _sheetDelay.Stop(); _sheetPlayer.Stop(); _cells = null;
            foreach (var image in _samples) image.Source = null;
        }
        private void QueueSheet()
        {
            StopSheet();
            if (_sheetMode.IsChecked != true || _iconToggle.IsChecked != true) return;
            _sheetStatus.Foreground = BrushOf("#C2C2C6");
            if (String.IsNullOrWhiteSpace(_sheetPath.Text)) {
                _sheetStatus.Text = "Choose a PNG, JPEG, BMP, GIF or WebP sheet. WebP requires FFmpeg."; return;
            }
            _sheetStatus.Text = "Reading sheet…";
            _sheetDelay.Start();
        }
        private async void LoadSheet()
        {
            if (_loadingSheet) { _retrySheet = true; return; }
            int revision = _sheetRevision, columns = _columns.SelectedIndex + 1, rows = _rows.SelectedIndex + 1;
            string path = _sheetPath.Text.Trim();
            _loadingSheet = true;
            try {
                var cells = await Task.Run(delegate {
                    return Array.ConvertAll(IconMedia.DecodeSheet(path, columns, rows), IconSource.Bitmap);
                });
                if (_sheetRevision != revision) return;
                _cells = cells; _sheetClock.Restart(); _previewClock.Restart();
                _sheetStatus.Text = "Previewing " + columns + " columns × " + rows + " rows";
                SyncSheetPreview(); RefreshActivityPreview();
            } catch (Exception ex) {
                if (_sheetRevision != revision) return;
                _sheetStatus.Foreground = BrushOf("#FFAA91"); _sheetStatus.Text = ex.Message;
            } finally {
                _loadingSheet = false;
                if (_retrySheet) { _retrySheet = false; _sheetDelay.Start(); }
            }
        }
        private void ShowCells()
        {
            if (_cells == null) return;
            int columns = _columns.SelectedIndex + 1;
            long tick = PreviewMotionEnabled ? _sheetClock.ElapsedMilliseconds * (int)_iconSpeed.Value / 10000 : 0;
            for (int i = 0; i < _samples.Length; i++) {
                int row = _rowChoices[i].SelectedIndex - (i == 0 ? 0 : 1);
                int length = _counts[i].SelectedIndex;
                if (length == 0) length = columns;
                _samples[i].Source = row < 0 ? _samples[0].Source : _cells[row * columns + (int)(tick % length)];
            }
        }

        private void SyncSheetPreview()
        {
            bool visible = PreviewMotionPolicy.ShouldRender(IsVisible && WindowState != WindowState.Minimized && _current == _iconSection, _iconToggle.IsChecked == true && _sheetMode.IsChecked == true);
            if (!visible || !PreviewMotionEnabled || _cells == null) {
                _sheetPlayer.Stop();
                if (visible && _cells != null) ShowCells();
                return;
            }
            if (!_sheetPlayer.IsEnabled) { _sheetClock.Restart(); _sheetPlayer.Start(); ShowCells(); }
        }
    }
}
