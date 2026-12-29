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

        private readonly Grid _body;
        private readonly TextBlock _plan, _primaryLabel, _primaryShare, _primaryReset, _secondaryLabel, _secondaryShare, _secondaryReset, _usedToday, _agentsToday, _providerTitle, _emptyState;
        private readonly Meter _primaryMeter, _secondaryMeter;
        private readonly ScrollViewer _chatScroll;
        private readonly StackPanel _chatRows, _providerRows;
        private readonly TextBlock _chatCount, _listHeading;
        private readonly Border _chatsCard, _providersCard, _agentsTodayCard, _quotaCard, _planChip, _emptyCard;
        private readonly StackPanel _secondaryRow;
        private readonly StackPanel _resetDetails;
        private ResetNotice _notice;
        private readonly Grid _header;
        private readonly FrostBackdrop _frost;
        internal TranslateTransform ContentMotion { get; private set; }
        private Preferences _preferences = new Preferences();
        private Dictionary<string, object> _frame;
        private string _chatKey, _providerKey;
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

            _body = new Grid();
            ContentMotion = new TranslateTransform();
            _body.RenderTransform = ContentMotion;
            _chatScroll = new ScrollViewer {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                CanContentScroll = false,
                Padding = new Thickness(0),
                Margin = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Top
            };
            string barStyle = "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{x:Type ScrollBar}'>" +
                "<Setter Property='Width' Value='8'/><Setter Property='MinWidth' Value='8'/><Setter Property='Background' Value='Transparent'/>" +
                "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='{x:Type ScrollBar}'><Grid Background='{TemplateBinding Background}'>" +
                "<Track x:Name='PART_Track' Orientation='{TemplateBinding Orientation}' IsDirectionReversed='True' Minimum='{TemplateBinding Minimum}' Maximum='{TemplateBinding Maximum}' Value='{TemplateBinding Value}' ViewportSize='{TemplateBinding ViewportSize}'>" +
                "<Track.Thumb><Thumb Background='#505661'><Thumb.Template><ControlTemplate TargetType='{x:Type Thumb}'>" +
                "<Grid Background='Transparent'><Border Width='3' HorizontalAlignment='Center' Background='{TemplateBinding Background}' CornerRadius='2'/></Grid></ControlTemplate></Thumb.Template></Thumb></Track.Thumb></Track></Grid></ControlTemplate></Setter.Value></Setter></Style>";
            _chatScroll.Resources.Add(typeof(ScrollBar), XamlReader.Parse(barStyle));
            string viewerTemplate = "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{x:Type ScrollViewer}'>" +
                "<Grid><Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='8'/></Grid.ColumnDefinitions>" +
                "<ScrollContentPresenter x:Name='PART_ScrollContentPresenter' Grid.Column='0' Content='{TemplateBinding Content}' ContentTemplate='{TemplateBinding ContentTemplate}' CanContentScroll='{TemplateBinding CanContentScroll}'/>" +
                "<ScrollBar x:Name='PART_VerticalScrollBar' Grid.Column='1' Orientation='Vertical' Visibility='{TemplateBinding ComputedVerticalScrollBarVisibility}' Value='{TemplateBinding VerticalOffset}' Maximum='{TemplateBinding ScrollableHeight}' ViewportSize='{TemplateBinding ViewportHeight}'/>" +
                "</Grid></ControlTemplate>";
            _chatScroll.Template = (ControlTemplate)XamlReader.Parse(viewerTemplate);
            var layers = new Grid();
            _frost = new FrostBackdrop();
            layers.Children.Add(_frost);
            _body.Margin = new Thickness(14, 12, 14, 12);
            layers.Children.Add(_body);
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
            AddBodyChild(_header, GridLength.Auto);

            _quotaCard = SurfaceCard(12, 10, 12, 10);
            var quota = new StackPanel();
            var allowanceHeading = new Grid();
            allowanceHeading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            allowanceHeading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            allowanceHeading.Children.Add(T("Allowance", MainText, 14, true));
            _usedToday = T("", SoftText, 12, true);
            Grid.SetColumn(_usedToday, 1); allowanceHeading.Children.Add(_usedToday);
            quota.Children.Add(allowanceHeading);
            TextBlock primaryLabel, primaryShare, primaryReset; Meter primaryMeter;
            StackPanel primaryRow = WindowRow("5-hour window", out primaryLabel, out primaryShare, out primaryMeter, out primaryReset);
            _primaryLabel = primaryLabel; _primaryShare = primaryShare; _primaryMeter = primaryMeter; _primaryReset = primaryReset;
            primaryRow.Margin = new Thickness(0, 8, 0, 0); quota.Children.Add(primaryRow);
            TextBlock secondaryLabel, secondaryShare, secondaryReset; Meter secondaryMeter;
            _secondaryRow = WindowRow("Weekly", out secondaryLabel, out secondaryShare, out secondaryMeter, out secondaryReset);
            _secondaryLabel = secondaryLabel; _secondaryShare = secondaryShare; _secondaryMeter = secondaryMeter; _secondaryReset = secondaryReset;
            _secondaryRow.Margin = new Thickness(0, 8, 0, 0); quota.Children.Add(_secondaryRow);
            _resetDetails = new StackPanel { Margin = new Thickness(0,8,0,0), Visibility=Visibility.Collapsed };
            quota.Children.Add(_resetDetails);
            _quotaCard.Child = quota;
            AddBodyChild(_quotaCard, GridLength.Auto);

            _chatsCard = new Border { Margin = new Thickness(0, 6, 0, 0) };
            var chats = new Grid();
            chats.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            chats.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var chatDivider = Divider(); chatDivider.VerticalAlignment = VerticalAlignment.Top; chats.Children.Add(chatDivider);
            var chatsHeading = new Grid { Margin = new Thickness(0, 7, 0, 3) };
            chatsHeading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); chatsHeading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _listHeading = T("Active chats", SoftText, 12, true);
            chatsHeading.Children.Add(_listHeading);
            _chatCount = T("0", CodexBlue, 12, true); Grid.SetColumn(_chatCount, 1); chatsHeading.Children.Add(_chatCount);
            Grid.SetRow(chatsHeading, 0); chats.Children.Add(chatsHeading);
            var agentList = new StackPanel();
            _chatRows = new StackPanel();
            agentList.Children.Add(_chatRows);
            _chatScroll.Content = agentList;
            Grid.SetRow(_chatScroll, 1);
            chats.Children.Add(_chatScroll);
            _chatsCard.Child = chats; AddBodyChild(_chatsCard, new GridLength(1, GridUnitType.Star));

            _providersCard = new Border { Margin = new Thickness(0, 6, 0, 0) };
            var providers = new StackPanel(); providers.Children.Add(Divider());
            _providerTitle = T("Other providers", SoftText, 12, true); _providerTitle.Margin = new Thickness(0, 6, 0, 0); providers.Children.Add(_providerTitle);
            _providerRows = new StackPanel { Margin = new Thickness(0, 2, 0, 0) }; providers.Children.Add(_providerRows);
            _providersCard.Child = providers;
            agentList.Children.Add(_providersCard);

            _emptyCard = new Border { Margin = new Thickness(0, 8, 0, 0) };
            var empty = new StackPanel(); empty.Children.Add(Divider());
            _emptyState = T("No active providers", SoftText, 12); _emptyState.Margin = new Thickness(0, 7, 0, 0); empty.Children.Add(_emptyState);
            _emptyCard.Child = empty; AddBodyChild(_emptyCard, GridLength.Auto);

            _agentsTodayCard = new Border { Margin = new Thickness(0, 6, 0, 0) };
            var agentsTodayStack = new StackPanel(); agentsTodayStack.Children.Add(Divider());
            var agentsTodayLine = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            agentsTodayLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            agentsTodayLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            agentsTodayLine.Children.Add(T("Agents run today", SoftText, 12));
            _agentsToday = T("--", Mint, 12, true);
            Grid.SetColumn(_agentsToday, 1); agentsTodayLine.Children.Add(_agentsToday);
            agentsTodayStack.Children.Add(agentsTodayLine);
            _agentsTodayCard.Child = agentsTodayStack; AddBodyChild(_agentsTodayCard, GridLength.Auto);

            Update(null);
        }

        // A live announcement is supplemental. Keep its links inside the
        // fixed allowance card so the chat list remains the only scroll area.
        internal bool SetResetNotice(ResetNotice notice)
        {
            if (!_codexEnabled || !_preferences.ShowResetNews) notice=null;
            if (ReferenceEquals(_notice,notice)) return false;
            _notice=notice;
            _resetDetails.Children.Clear();
            _resetDetails.Visibility=notice==null ? Visibility.Collapsed : Visibility.Visible;
            if (notice==null) return true;
            _resetDetails.Children.Add(Divider());
            var details=new Grid { Margin=new Thickness(0,6,0,0) };
            details.ColumnDefinitions.Add(new ColumnDefinition());
            details.ColumnDefinitions.Add(new ColumnDefinition { Width=GridLength.Auto });
            details.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
            details.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
            var heading=T(notice.Tentative ? "Possible reset" : "Expected reset",notice.Tentative ? Amber : Mint,13,true);
            var timing=T(notice.Timing,SoftText,12);
            timing.Margin=new Thickness(0,2,0,0);
            Grid.SetRow(timing,1);
            details.Children.Add(heading);
            details.Children.Add(timing);
            var post=T("",CodexBlue,12,true);
            post.HorizontalAlignment=HorizontalAlignment.Right;
            post.Inlines.Add(ResetLinks.Link(notice,true,CodexBlue));
            Grid.SetColumn(post,1);
            details.Children.Add(post);
            var credit=T("",SoftText,12);
            credit.HorizontalAlignment=HorizontalAlignment.Right;
            credit.Margin=new Thickness(10,2,0,0);
            credit.Inlines.Add(ResetLinks.Link(notice,false,SoftText));
            Grid.SetColumn(credit,1); Grid.SetRow(credit,1);
            details.Children.Add(credit);
            _resetDetails.Children.Add(details);
            return true;
        }

        private void AddBodyChild(UIElement child, GridLength height)
        {
            _body.RowDefinitions.Add(new RowDefinition { Height = height });
            Grid.SetRow(child, _body.RowDefinitions.Count - 1);
            _body.Children.Add(child);
        }

        public void ApplyPreferences(Preferences preferences)
        {
            if (preferences == null) return;
            _preferences = preferences.Clone();
            _providerKey = null;
            Update(_frame);
        }

        internal void SetFrost(bool enabled, int transparencyPercent, int blurRadius)
        {
            _frost.EdgeBrightness=_preferences.GlassEdgeBrightness;
            _frost.Configure(enabled,transparencyPercent,blurRadius,CornerRadius.TopLeft);
        }

        internal void SetFrostSnapshot(System.Windows.Media.Imaging.BitmapSource snapshot)
        { _frost.SetSnapshot(snapshot); }

        internal void SetFrostOrigin(Dock origin) { _frost.Origin=origin; }
        internal void SetFrostMotion(double amount) { _frost.SetOpenness(amount); }

        internal void ClearFrostSnapshot()
        { _frost.ClearSnapshot(); }

        public void Update(Dictionary<string, object> frame)
        {
            _frame = frame;
            IDictionary<string, object> codex = Obj(frame, "codex");
            IDictionary<string, object> primary = Obj(codex, "primary"), secondary = Obj(codex, "secondary");
            _codexEnabled = ContainsProvider("codex");
            if (!_codexEnabled || !_preferences.ShowResetNews) SetResetNotice(null);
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

            IList chats = Arr(codex, "agents"); string chatKey = ChatKey(chats);
            if (!String.Equals(_chatKey, chatKey, StringComparison.Ordinal)) { _chatKey = chatKey; RenderChats(chats); }
            _chatCount.Text = (chats == null ? 0 : ValidChatCount(chats)).ToString(CultureInfo.InvariantCulture);
            _chatCount.Visibility = _codexEnabled && ValidChatCount(chats) > 0 ? Visibility.Visible : Visibility.Collapsed;

            IList providers = Arr(frame, "providers"); string providerKey = ProviderKey(providers);
            if (!String.Equals(_providerKey, providerKey, StringComparison.Ordinal)) { _providerKey = providerKey; RenderProviders(providers); }
            UpdateProviderVisibility();

            double? usedToday = Num(codex, "used_today_pct");
            _usedToday.Text = usedToday.HasValue
                ? (Bool(codex, "usage_today_partial") ? "≈" : "") + usedToday.Value.ToString("0.#", CultureInfo.InvariantCulture) + "% used today"
                : "";
            _usedToday.Visibility = usedToday.HasValue ? Visibility.Visible : Visibility.Collapsed;
            double? agentsToday = Num(codex, "agents_today");
            _agentsToday.Text = agentsToday.HasValue
                ? agentsToday.Value.ToString("0", CultureInfo.InvariantCulture) + (Bool(codex, "agents_today_partial") ? "+" : "")
                : "--";
            _agentsTodayCard.Visibility = _codexEnabled ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateProviderVisibility()
        {
            bool codexEnabled = ContainsProvider("codex");
            _quotaCard.Visibility = codexEnabled ? Visibility.Visible : Visibility.Collapsed;
            _providersCard.Visibility = _providerRows.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            bool hasChats = codexEnabled && _chatRows.Children.Count > 0;
            _chatRows.Visibility = hasChats ? Visibility.Visible : Visibility.Collapsed;
            _chatsCard.Visibility = hasChats || _providerRows.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _listHeading.Text = hasChats ? "Active chats" : "Providers";
            _providerTitle.Visibility = hasChats ? Visibility.Visible : Visibility.Collapsed;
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
        internal static string ResetDate(long unix)
        {
            return DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime().ToString("MMM d, HH:mm", CultureInfo.InvariantCulture);
        }

        private static string ResetLabel(IDictionary<string, object> data)
        {
            if (data != null && Bool(data, "estimated_reset")) return "Estimated after reset · awaiting Codex";
            double? at = Num(data, "reset_at"); if (!at.HasValue) return "Reset time unavailable";
            if (at.Value <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return "Window reset due";
            try { return "Resets " + ResetDate((long)at.Value) + " (" + Countdown(at.Value) + ")"; }
            catch { return "Reset time unavailable"; }
        }
        internal static string Countdown(double unix)
        { double minutes = (unix - DateTimeOffset.UtcNow.ToUnixTimeSeconds()) / 60.0; if (minutes <= 0) return "now"; TimeSpan span = TimeSpan.FromMinutes(minutes); return span.TotalDays >= 1 ? "in " + (int)span.TotalDays + "d " + span.Hours + "h" : span.TotalHours >= 1 ? "in " + (int)span.TotalHours + "h " + span.Minutes + "m" : "in " + Math.Max(1, span.Minutes) + "m"; }

        private static string ChatKey(IList list)
        { var b = new StringBuilder(); if (list != null) foreach (object x in list) { var d = x as IDictionary<string, object>; if (d != null) b.Append(StringOr(d, "id", "")).Append('|').Append(StringOr(d, "title", "")).Append('|').Append(StringOr(d, "model", "")).Append('|').Append(StringOr(d, "effort", "")).Append(';'); } return b.ToString(); }
        private static string ProviderKey(IList list)
        { var b = new StringBuilder(); if (list != null) foreach (object x in list) { var d = x as IDictionary<string, object>; if (d != null) b.Append(StringOr(d, "id", "")).Append('|').Append(Bool(d, "available")).Append('|').Append(StringOr(d, "status", "")).Append('|').Append(StringOr(d, "model", "")).Append('|').Append(StringOr(d, "quota_label", "")).Append('|').Append(Num(d, "tokens_today")).Append('|').Append(Bool(d, "tokens_partial")).Append('|').Append(Num(d, "active_count")).Append(';'); } return b.ToString(); }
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

    }
}
