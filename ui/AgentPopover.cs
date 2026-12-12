// Read-only Codex allowance and active chat popover. C# 5 / .NET Framework 4.8.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Markup;
using System.Windows.Shapes;

namespace BetterMonitor
{
    /// <summary>A compact Codex-first view for the hover popover host.</summary>
    public sealed class AgentPopover : Border
    {
        private static readonly Brush Card = BrushOf("#CF111318");
        private static readonly Brush CardRaised = BrushOf("#D6171A20");
        private static readonly Brush Edge = BrushOf("#292D35");
        private static readonly Brush MainText = BrushOf("#F3F4F6");
        private static readonly Brush SoftText = BrushOf("#A2A8B3");
        private static readonly Brush DimText = BrushOf("#747B87");
        private static readonly Brush CodexBlue = BrushOf("#8FB7FF");
        private static readonly Brush Mint = BrushOf("#83D5B2");
        private static readonly Brush Amber = BrushOf("#EBC47E");

        private readonly StackPanel _body;
        private readonly TextBlock _plan, _primaryLabel, _primaryShare, _primaryReset, _secondaryLabel, _secondaryShare, _secondaryReset, _cost, _providerTitle, _emptyState;
        private readonly Meter _primaryMeter, _secondaryMeter;
        private readonly UsageLine _chart;
        private readonly StackPanel _chatRows, _providerRows;
        private readonly TextBlock _chatCount;
        private readonly Border _chatsCard, _providersCard, _costCard, _chartCard, _quotaCard, _planChip, _emptyCard;
        private readonly StackPanel _secondaryRow;
        private readonly Grid _header;
        private readonly FrostBackdrop _frost;
        private Preferences _preferences = new Preferences();
        private Dictionary<string, object> _frame;
        private string _chatKey, _providerKey, _historyKey;
        private IList _history, _lastProviders;
        private bool _codexEnabled;

        public AgentPopover(string logoGeometry)
        {
            Width = 368;
            MaxWidth = 380;
            MaxHeight = 500;
            Background = Brushes.Transparent;
            BorderBrush = BrushOf("#30343D");
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(22);
            SnapsToDevicePixels = true;

            _body = new StackPanel();
            var scroll = new ScrollViewer {
                MaxHeight = 470,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                CanContentScroll = true,
                Padding = new Thickness(0, 0, 2, 0),
                Margin = new Thickness(14, 12, 14, 12)
            };
            string barStyle = "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{x:Type ScrollBar}'>" +
                "<Setter Property='Width' Value='6'/><Setter Property='Background' Value='Transparent'/>" +
                "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='{x:Type ScrollBar}'><Grid Background='{TemplateBinding Background}'>" +
                "<Track x:Name='PART_Track' Orientation='{TemplateBinding Orientation}' IsDirectionReversed='True' Minimum='{TemplateBinding Minimum}' Maximum='{TemplateBinding Maximum}' Value='{TemplateBinding Value}' ViewportSize='{TemplateBinding ViewportSize}'>" +
                "<Track.Thumb><Thumb Background='#505661' Margin='1'><Thumb.Template><ControlTemplate TargetType='{x:Type Thumb}'>" +
                "<Border Background='{TemplateBinding Background}' CornerRadius='3'/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb></Track></Grid></ControlTemplate></Setter.Value></Setter></Style>";
            scroll.Resources.Add(typeof(ScrollBar), XamlReader.Parse(barStyle));
            scroll.Content = _body;
            var layers = new Grid();
            _frost = new FrostBackdrop();
            layers.Children.Add(_frost);
            layers.Children.Add(scroll);
            Child = layers;

            _header = new Grid { Margin = new Thickness(1, 0, 1, 8) };
            _header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var markBox = new Border {
                Width = 34, Height = 34, CornerRadius = new CornerRadius(12),
                Background = BrushOf("#1B2638"), BorderBrush = BrushOf("#2B3D59"), BorderThickness = new Thickness(1),
                Child = CreateMark(logoGeometry), VerticalAlignment = VerticalAlignment.Center
            };
            FrameworkElement mark = markBox.Child as FrameworkElement;
            if (mark != null) { mark.Width = 20; mark.Height = 20; mark.HorizontalAlignment = HorizontalAlignment.Center; mark.VerticalAlignment = VerticalAlignment.Center; }
            _header.Children.Add(markBox);
            var title = T("Codex", MainText, 17, true); title.Margin = new Thickness(11, 0, 0, 0);
            Grid.SetColumn(title, 1); _header.Children.Add(title);
            _plan = T("Plus", SoftText, 12, true);
            _planChip = new Border { Background = CardRaised, BorderBrush = Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 4, 9, 4), Child = _plan, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(_planChip, 1); _planChip.HorizontalAlignment = HorizontalAlignment.Right; _header.Children.Add(_planChip);
            _body.Children.Add(_header);

            _quotaCard = SurfaceCard(12, 10, 12, 10);
            var quota = new StackPanel();
            quota.Children.Add(T("Allowance", MainText, 14, true));
            TextBlock primaryLabel, primaryShare, primaryReset; Meter primaryMeter;
            StackPanel primaryRow = WindowRow("5-hour window", out primaryLabel, out primaryShare, out primaryMeter, out primaryReset);
            _primaryLabel = primaryLabel; _primaryShare = primaryShare; _primaryMeter = primaryMeter; _primaryReset = primaryReset;
            primaryRow.Margin = new Thickness(0, 8, 0, 0); quota.Children.Add(primaryRow);
            TextBlock secondaryLabel, secondaryShare, secondaryReset; Meter secondaryMeter;
            _secondaryRow = WindowRow("Weekly", out secondaryLabel, out secondaryShare, out secondaryMeter, out secondaryReset);
            _secondaryLabel = secondaryLabel; _secondaryShare = secondaryShare; _secondaryMeter = secondaryMeter; _secondaryReset = secondaryReset;
            _secondaryRow.Margin = new Thickness(0, 8, 0, 0); quota.Children.Add(_secondaryRow);
            _quotaCard.Child = quota;
            _body.Children.Add(_quotaCard);

            _chartCard = new Border { Margin = new Thickness(0, 8, 0, 0) };
            var chartStack = new StackPanel();
            chartStack.Children.Add(Divider());
            var chartTitle = T("Usage history", SoftText, 12, true); chartTitle.Margin = new Thickness(0, 7, 0, 2); chartStack.Children.Add(chartTitle);
            _chart = new UsageLine(); _chart.Height = 42; chartStack.Children.Add(_chart);
            _chartCard.Child = chartStack; _body.Children.Add(_chartCard);

            _chatsCard = new Border { Margin = new Thickness(0, 6, 0, 0) };
            var chats = new StackPanel();
            chats.Children.Add(Divider());
            var chatsHeading = new Grid { Margin = new Thickness(0, 7, 0, 3) };
            chatsHeading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); chatsHeading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            chatsHeading.Children.Add(T("Active chats", SoftText, 12, true));
            _chatCount = T("0", CodexBlue, 12, true); Grid.SetColumn(_chatCount, 1); chatsHeading.Children.Add(_chatCount);
            chats.Children.Add(chatsHeading); _chatRows = new StackPanel(); chats.Children.Add(_chatRows);
            _chatsCard.Child = chats; _body.Children.Add(_chatsCard);

            _providersCard = new Border { Margin = new Thickness(0, 6, 0, 0) };
            var providers = new StackPanel(); providers.Children.Add(Divider());
            _providerTitle = T("Other providers", SoftText, 12, true); _providerTitle.Margin = new Thickness(0, 6, 0, 0); providers.Children.Add(_providerTitle);
            _providerRows = new StackPanel { Margin = new Thickness(0, 2, 0, 0) }; providers.Children.Add(_providerRows);
            _providersCard.Child = providers; _body.Children.Add(_providersCard);

            _emptyCard = new Border { Margin = new Thickness(0, 8, 0, 0) };
            var empty = new StackPanel(); empty.Children.Add(Divider());
            _emptyState = T("No active providers", SoftText, 12); _emptyState.Margin = new Thickness(0, 7, 0, 0); empty.Children.Add(_emptyState);
            _emptyCard.Child = empty; _body.Children.Add(_emptyCard);

            _costCard = new Border { Margin = new Thickness(0, 6, 0, 0) };
            var costStack = new StackPanel(); costStack.Children.Add(Divider());
            _cost = T("", SoftText, 12); _cost.Margin = new Thickness(0, 6, 0, 0); costStack.Children.Add(_cost);
            _costCard.Child = costStack; _body.Children.Add(_costCard);

            Update(null);
        }

        public void ApplyPreferences(Preferences preferences)
        {
            if (preferences == null) return;
            _preferences = preferences.Clone();
            _providerKey = null;
            Update(_frame);
        }

        internal void SetFrost(bool enabled, int transparencyPercent, int blurRadius)
        { _frost.Configure(enabled, transparencyPercent, blurRadius, CornerRadius.TopLeft); }

        internal void SetFrostSnapshot(System.Windows.Media.Imaging.BitmapSource snapshot)
        { _frost.SetSnapshot(snapshot); }

        internal void ClearFrostSnapshot()
        { _frost.ClearSnapshot(); }

        public void Update(Dictionary<string, object> frame)
        {
            _frame = frame;
            IDictionary<string, object> codex = Obj(frame, "codex");
            IDictionary<string, object> primary = Obj(codex, "primary"), secondary = Obj(codex, "secondary");
            _codexEnabled = ContainsProvider("codex");
            _header.Visibility = _codexEnabled ? Visibility.Visible : Visibility.Collapsed;
            double? remaining = Remaining(primary);
            string plan = StringOr(codex, "plan", "");
            _plan.Text = plan;
            _planChip.Visibility = String.IsNullOrWhiteSpace(plan) ? Visibility.Collapsed : Visibility.Visible;
            _primaryMeter.Set(remaining, CodexBlue);
            _primaryLabel.Text = WindowLabel(Num(primary, "window_minutes"), true);
            _primaryShare.Text = remaining.HasValue ? Math.Round(remaining.Value).ToString("0", CultureInfo.InvariantCulture) + "% remaining" : "Remaining --";
            _primaryReset.Text = ResetLabel(primary);
            SetWindow(_secondaryRow, _secondaryLabel, _secondaryShare, _secondaryMeter, _secondaryReset, secondary);

            IList history = Arr(codex, "history") ?? Arr(primary, "history");
            string nextHistoryKey = HistoryKey(history);
            if (!String.Equals(_historyKey, nextHistoryKey, StringComparison.Ordinal)) {
                _historyKey = nextHistoryKey; _history = history; _chart.SetHistory(history);
            }
            _chartCard.Visibility = _codexEnabled && _preferences.ShowGraph && HasHistory(history) ? Visibility.Visible : Visibility.Collapsed;

            IList chats = Arr(codex, "agents"); string chatKey = ChatKey(chats);
            if (!String.Equals(_chatKey, chatKey, StringComparison.Ordinal)) { _chatKey = chatKey; RenderChats(chats); }
            _chatCount.Text = (chats == null ? 0 : ValidChatCount(chats)).ToString(CultureInfo.InvariantCulture);
            _chatCount.Visibility = ValidChatCount(chats) > 1 ? Visibility.Visible : Visibility.Collapsed;
            _chatsCard.Visibility = _codexEnabled && chats != null && ValidChatCount(chats) > 0 ? Visibility.Visible : Visibility.Collapsed;

            IList providers = Arr(frame, "providers"); _lastProviders = providers; string providerKey = ProviderKey(providers);
            if (!String.Equals(_providerKey, providerKey, StringComparison.Ordinal)) { _providerKey = providerKey; RenderProviders(providers); }
            UpdateProviderVisibility();

            double? cost = Num(codex, "cost_today_usd");
            _cost.Text = cost.HasValue ? "Estimated today   $" + cost.Value.ToString("0.00", CultureInfo.InvariantCulture) + (Bool(codex, "cost_partial") ? "  ·  partial" : "") : "";
            _costCard.Visibility = _codexEnabled && _preferences.ShowCost && cost.HasValue ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateProviderVisibility()
        {
            bool codexEnabled = ContainsProvider("codex");
            _quotaCard.Visibility = codexEnabled ? Visibility.Visible : Visibility.Collapsed;
            _providersCard.Visibility = _providerRows.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _providerTitle.Text = codexEnabled ? "Other providers" : "Active providers";
            _emptyCard.Visibility = !codexEnabled && _providerRows.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private StackPanel WindowRow(string title, out TextBlock label, out TextBlock share, out Meter meter, out TextBlock reset)
        {
            var stack = new StackPanel();
            var line = new Grid(); line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            label = T(title, MainText, 13, true); share = T("Remaining --", SoftText, 12, true);
            line.Children.Add(label); Grid.SetColumn(share, 1); line.Children.Add(share); stack.Children.Add(line);
            meter = new Meter { Height = 5, Margin = new Thickness(0, 4, 0, 2) }; stack.Children.Add(meter);
            reset = T("Reset time unavailable", SoftText, 12); stack.Children.Add(reset);
            return stack;
        }

        private void SetWindow(StackPanel row, TextBlock label, TextBlock share, Meter meter, TextBlock reset, IDictionary<string, object> data)
        {
            row.Visibility = data == null ? Visibility.Collapsed : Visibility.Visible;
            if (data == null) return;
            double? left = Remaining(data); meter.Set(left, left.HasValue && left.Value < 20 ? Amber : CodexBlue);
            label.Text = WindowLabel(Num(data, "window_minutes"), false);
            share.Text = left.HasValue ? Math.Round(left.Value).ToString("0", CultureInfo.InvariantCulture) + "% remaining" : "Remaining --";
            reset.Text = ResetLabel(data);
        }

        private void RenderChats(IList chats)
        {
            _chatRows.Children.Clear();
            if (chats == null) return;
            foreach (object item in chats)
            {
                IDictionary<string, object> chat = item as IDictionary<string, object>; if (chat == null) continue;
                string title = StringOr(chat, "title", "Codex chat");
                string model = StringOr(chat, "model", ""); string effort = StringOr(chat, "effort", "");
                var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = Mint, Margin = new Thickness(1, 8, 8, 0), VerticalAlignment = VerticalAlignment.Top });
                var copy = new StackPanel(); copy.Children.Add(T(title, MainText, 13, true));
                string detail = model; if (!String.IsNullOrWhiteSpace(effort)) detail += (detail.Length == 0 ? "" : "  ·  ") + effort + " effort";
                if (!String.IsNullOrWhiteSpace(detail)) copy.Children.Add(T(detail, SoftText, 12));
                Grid.SetColumn(copy, 1); row.Children.Add(copy); _chatRows.Children.Add(row);
            }
        }

        private void RenderProviders(IList rows)
        {
            _providerRows.Children.Clear();
            if (rows == null) return;
            foreach (object item in rows)
            {
                IDictionary<string, object> p = item as IDictionary<string, object>; if (p == null) continue;
                string id = StringOr(p, "id", ""); if (!ContainsProvider(id) || id == "codex" || !ShouldShowProvider(p)) continue;
                string name = StringOr(p, "name", id);
                var row = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
                var head = new Grid(); head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                head.Children.Add(T(name, MainText, 13, true));
                double? active = Num(p, "active_count");
                if (active.HasValue) { TextBlock count = T(active.Value.ToString("0", CultureInfo.InvariantCulture) + " active", Mint, 12, true); Grid.SetColumn(count, 1); head.Children.Add(count); }
                row.Children.Add(head);
                string model = StringOr(p, "model", ""), quota = StringOr(p, "quota_label", ""); double? tokens = Num(p, "tokens_today");
                string detail = model;
                if (tokens.HasValue) detail += (detail.Length == 0 ? "" : "  ·  ") + FormatCount(tokens.Value) + (Bool(p, "tokens_partial") ? " observed tokens" : " tokens today");
                if (!String.IsNullOrWhiteSpace(quota)) detail += (detail.Length == 0 ? "" : "  ·  ") + quota;
                if (!String.IsNullOrWhiteSpace(detail)) row.Children.Add(T(detail, SoftText, 12));
                _providerRows.Children.Add(row);
            }
        }

        private bool ContainsProvider(string id)
        {
            string[] providers = _preferences.Providers ?? new string[0];
            foreach (string value in providers) if (String.Equals(value, id, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private bool ShouldShowProvider(IDictionary<string, object> p)
        {
            if (!Bool(p, "available")) return false;
            double? active = Num(p, "active_count");
            if (active.HasValue && active.Value > 0) return true;
            if (!ShowIdleUsage()) return false;
            double? tokens = Num(p, "tokens_today");
            return (tokens.HasValue && tokens.Value > 0) || !String.IsNullOrWhiteSpace(StringOr(p, "quota_label", ""));
        }

        private bool ShowIdleUsage()
        {
            return _preferences.PluginShowIdleUsage;
        }

        private static int ValidChatCount(IList chats)
        { int count = 0; if (chats != null) foreach (object item in chats) if (item is IDictionary<string, object>) count++; return count; }

        private static Border SurfaceCard(double left, double top, double right, double bottom)
        { return new Border { Background = Card, BorderBrush = Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(15), Padding = new Thickness(left, top, right, bottom) }; }

        private static Border Divider()
        { return new Border { Height = 1, Background = Edge, Opacity = 0.75 }; }

        private static TextBlock T(string text, Brush color, double size, bool bold = false, double spacing = 0)
        { return new TextBlock { Text = text, Foreground = color, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, FontFamily = new FontFamily("Segoe UI"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }; }

        private static FrameworkElement CreateMark(string geometry)
        {
            if (!String.IsNullOrWhiteSpace(geometry)) try { return new Viewbox { Stretch = Stretch.Uniform, Child = new Path { Data = Geometry.Parse(geometry), Fill = CodexBlue } }; } catch { }
            return new TextBlock { Text = "✳", Foreground = CodexBlue, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        }

        private static string WindowLabel(double? minutes, bool primary)
        {
            if (!minutes.HasValue || minutes.Value <= 0) return primary ? "Primary window" : "Longer window";
            if (minutes.Value == 10080) return "Weekly";
            if (minutes.Value >= 1440 && minutes.Value % 1440 == 0) return ((int)(minutes.Value / 1440)).ToString(CultureInfo.InvariantCulture) + "-day window";
            if (minutes.Value >= 60 && minutes.Value % 60 == 0) return ((int)(minutes.Value / 60)).ToString(CultureInfo.InvariantCulture) + "-hour window";
            return Math.Round(minutes.Value).ToString("0", CultureInfo.InvariantCulture) + "-minute window";
        }
        private static string ResetLabel(IDictionary<string, object> data)
        {
            if (data != null && Bool(data, "estimated_reset")) return "Estimated after reset · awaiting Codex";
            double? at = Num(data, "reset_at"); if (!at.HasValue) return "Reset time unavailable";
            if (at.Value <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return "Window reset due";
            try { return "Resets " + DateTimeOffset.FromUnixTimeSeconds((long)at.Value).ToLocalTime().ToString("MMM d, HH:mm", CultureInfo.CurrentCulture) + " (" + Countdown(at.Value) + ")"; }
            catch { return "Reset time unavailable"; }
        }
        private static string Countdown(double unix)
        { double minutes = (unix - DateTimeOffset.UtcNow.ToUnixTimeSeconds()) / 60.0; if (minutes <= 0) return "now"; TimeSpan span = TimeSpan.FromMinutes(minutes); return span.TotalDays >= 1 ? "in " + (int)span.TotalDays + "d " + span.Hours + "h" : span.TotalHours >= 1 ? "in " + (int)span.TotalHours + "h " + span.Minutes + "m" : "in " + Math.Max(1, span.Minutes) + "m"; }

        private static bool HasHistory(IList history) { if (history == null) return false; int n = 0; foreach (object item in history) if (item is IDictionary<string, object> && Num(item as IDictionary<string, object>, "remaining").HasValue) n++; return n > 1; }
        private static string ChatKey(IList list)
        { var b = new StringBuilder(); if (list != null) foreach (object x in list) { var d = x as IDictionary<string, object>; if (d != null) b.Append(StringOr(d, "id", "")).Append('|').Append(StringOr(d, "title", "")).Append('|').Append(StringOr(d, "model", "")).Append('|').Append(StringOr(d, "effort", "")).Append(';'); } return b.ToString(); }
        private static string ProviderKey(IList list)
        { var b = new StringBuilder(); if (list != null) foreach (object x in list) { var d = x as IDictionary<string, object>; if (d != null) b.Append(StringOr(d, "id", "")).Append('|').Append(Bool(d, "available")).Append('|').Append(StringOr(d, "status", "")).Append('|').Append(StringOr(d, "model", "")).Append('|').Append(StringOr(d, "quota_label", "")).Append('|').Append(Num(d, "tokens_today")).Append('|').Append(Bool(d, "tokens_partial")).Append('|').Append(Num(d, "active_count")).Append(';'); } return b.ToString(); }
        private static string HistoryKey(IList list)
        { var b = new StringBuilder(); if (list != null) foreach (object x in list) { var d = x as IDictionary<string, object>; if (d != null) b.Append(Num(d, "at")).Append(':').Append(Num(d, "remaining")).Append(';'); } return b.ToString(); }

        private static Brush BrushOf(string value) { Brush b = (Brush)new BrushConverter().ConvertFromString(value); b.Freeze(); return b; }
        private static IDictionary<string, object> Obj(IDictionary<string, object> d, string key) { return d != null && d.ContainsKey(key) ? d[key] as IDictionary<string, object> : null; }
        private static IList Arr(IDictionary<string, object> d, string key) { return d != null && d.ContainsKey(key) ? d[key] as IList : null; }
        private static double? Num(IDictionary<string, object> d, string key) { if (d == null || !d.ContainsKey(key) || d[key] == null) return null; try { return Convert.ToDouble(d[key], CultureInfo.InvariantCulture); } catch { return null; } }
        private static bool Bool(IDictionary<string, object> d, string key) { return d != null && d.ContainsKey(key) && d[key] != null && Convert.ToBoolean(d[key], CultureInfo.InvariantCulture); }
        private static string StringOr(IDictionary<string, object> d, string key, string fallback) { return d != null && d.ContainsKey(key) && d[key] != null ? Convert.ToString(d[key], CultureInfo.InvariantCulture) : fallback; }
        private static double? Remaining(IDictionary<string, object> d) { double? used = Num(d, "used_pct"); if (!used.HasValue) return null; double? reset = Num(d, "reset_at"); if (reset.HasValue && reset.Value <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return null; return Math.Max(0, Math.Min(100, 100 - used.Value)); }
        private static string FormatCount(double n) { return n >= 1000000 ? (n / 1000000).ToString("0.#", CultureInfo.InvariantCulture) + "M" : n >= 1000 ? (n / 1000).ToString("0.#", CultureInfo.InvariantCulture) + "K" : n.ToString("0", CultureInfo.InvariantCulture); }

        private sealed class Meter : FrameworkElement
        {
            private double _value;
            private Brush _tint = CodexBlue;
            public Meter() { Height = 7; }
            public void Set(double? remaining, Brush tint)
            {
                double value = remaining.HasValue ? Math.Max(0, Math.Min(100, remaining.Value)) / 100.0 : 0;
                if (Math.Abs(_value - value) < 0.0001 && Object.Equals(_tint, tint)) return;
                _value = value; _tint = tint; InvalidateVisual();
            }
            protected override void OnRender(DrawingContext dc)
            {
                double w = ActualWidth, h = ActualHeight; if (w <= 0 || h <= 0) return;
                dc.DrawRoundedRectangle(BrushOf("#292D35"), null, new Rect(0, 0, w, h), h / 2, h / 2);
                if (_value > 0) dc.DrawRoundedRectangle(_tint, null, new Rect(0, 0, Math.Max(h, w * _value), h), h / 2, h / 2);
            }
        }

        private sealed class UsageLine : FrameworkElement
        {
            private IList _values;
            public void SetHistory(IList history) { _values = history; InvalidateVisual(); }
            protected override void OnRender(DrawingContext dc)
            {
                double w = ActualWidth, h = ActualHeight; if (w <= 0 || h <= 0) return;
                double plot = h - 13;
                for (int i = 1; i <= 2; i++) { double y = plot * i / 3; dc.DrawLine(new Pen(Edge, 1), new Point(0, y), new Point(w, y)); }
                var samples = new List<Sample>();
                if (_values != null) foreach (object item in _values) { var d = item as IDictionary<string, object>; double? r = Num(d, "remaining"); if (r.HasValue) samples.Add(new Sample { At = Num(d, "at"), Remaining = Math.Max(0, Math.Min(100, r.Value)) }); }
                var pts = new List<Point>();
                foreach (Sample sample in samples) pts.Add(new Point(0, (100 - sample.Remaining) * (plot - 4) / 100 + 2));
                if (pts.Count < 2) return;
                double first = samples[0].At.GetValueOrDefault(), last = samples[samples.Count - 1].At.GetValueOrDefault();
                bool timed = samples[0].At.HasValue && samples[samples.Count - 1].At.HasValue && last > first;
                for (int i = 0; i < pts.Count; i++) pts[i] = new Point(timed ? Math.Max(0, Math.Min(1, (samples[i].At.GetValueOrDefault() - first) / (last - first))) * w : i * w / (pts.Count - 1), pts[i].Y);
                var path = new StreamGeometry(); using (StreamGeometryContext g = path.Open())
                {
                    g.BeginFigure(pts[0], false, false);
                    for (int i = 0; i < pts.Count - 1; i++)
                    {
                        Point p0 = pts[Math.Max(0, i - 1)], p1 = pts[i], p2 = pts[i + 1], p3 = pts[Math.Min(pts.Count - 1, i + 2)];
                        Point c1 = new Point(p1.X + (p2.X - p0.X) / 6, p1.Y + (p2.Y - p0.Y) / 6);
                        Point c2 = new Point(p2.X - (p3.X - p1.X) / 6, p2.Y - (p3.Y - p1.Y) / 6);
                        g.BezierTo(c1, c2, p2, true, false);
                    }
                }
                path.Freeze(); dc.DrawGeometry(null, new Pen(CodexBlue, 1.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, path);
                dc.DrawEllipse(CodexBlue, null, pts[pts.Count - 1], 2.5, 2.5);
                if (timed)
                {
                    double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
                    string startLabel = LocalTimeLabel(first), endLabel = LocalTimeLabel(last);
                    if (startLabel.Length > 0) { var left = new FormattedText(startLabel, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 9, SoftText, dip); dc.DrawText(left, new Point(0, h - left.Height)); }
                    if (endLabel.Length > 0) { var right = new FormattedText(endLabel, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 9, SoftText, dip); dc.DrawText(right, new Point(Math.Max(0, w - right.Width), h - right.Height)); }
                }
            }
            private struct Sample { public double? At; public double Remaining; }
            private static string LocalTimeLabel(double seconds)
            { try { return DateTimeOffset.FromUnixTimeSeconds((long)seconds).ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture); } catch { return ""; } }
        }
    }
}
