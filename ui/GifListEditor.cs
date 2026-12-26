using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace BetterMonitor
{
    internal sealed partial class PluginOptions
    {
        private const int MaxIconsPerState = 12;

        private void ReadGifOptions(Preferences target)
        {
            string primary;
            string[] extras;
            _idleGifs.GetPaths(out primary, out extras);
            target.IconPath = primary;
            target.IdleGifs = extras;
            target.ShuffleIdle = _idleGifs.Shuffle;
            _workingGifs.GetPaths(out primary, out extras);
            target.WorkingIconPath = primary;
            target.WorkingGifs = extras;
            target.ShuffleWorking = _workingGifs.Shuffle;
        }

        // The primary path can also be an image, video or character pack.
        // Additional entries are GIFs and are played as separate choices.
        private sealed class GifListEditor
        {
            private readonly PluginOptions _owner;
            private readonly TextBox _primary;
            private readonly List<string> _paths;
            private readonly TextBlock _caption, _status;
            private readonly ListBox _list;
            private readonly Button _add, _remove, _clear;
            private readonly CheckBox _shuffle;

            public bool Shuffle { get { return _shuffle.IsChecked == true; } }

            public GifListEditor(PluginOptions owner, Panel parent, TextBox primary, string state, string[] paths, bool shuffle)
            {
                _owner = owner;
                _primary = primary;
                _paths = new List<string>(paths ?? new string[0]);
                var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
                parent.Children.Add(panel);
                _caption = Label("", 11, false);
                panel.Children.Add(_caption);
                _list = new ListBox {
                    SelectionMode = SelectionMode.Extended, MaxHeight = 104,
                    Background = BrushOf("#202124"), Foreground = BrushOf("#F5F5F5"),
                    BorderBrush = BrushOf("#505053"), Margin = new Thickness(0, 0, 0, 5)
                };
                AutomationProperties.SetName(_list, state + " additional GIFs");
                AutomationProperties.SetHelpText(_list, "Select GIFs to remove. Use Control or Shift to select more than one.");
                ScrollViewer.SetVerticalScrollBarVisibility(_list, ScrollBarVisibility.Auto);
                panel.Children.Add(_list);
                var actions = new StackPanel { Orientation = Orientation.Horizontal };
                _add = SmallButton("Add GIFs…", state + " add GIFs");
                _remove = SmallButton("Remove", state + " remove selected GIFs");
                _clear = SmallButton("Clear extras", state + " clear additional GIFs");
                actions.Children.Add(_add); actions.Children.Add(_remove); actions.Children.Add(_clear);
                panel.Children.Add(actions);
                _status = Label("", 11, false);
                _status.Visibility = Visibility.Collapsed;
                _status.Margin = new Thickness(0, 4, 0, 0);
                panel.Children.Add(_status);
                string title = "Shuffle " + state.ToLowerInvariant() + " GIFs";
                _shuffle = new CheckBox { Style=(Style)owner.FindResource("SettingSwitch"), IsChecked=shuffle };
                AutomationProperties.SetName(_shuffle,title); owner.AnimateSwitch(_shuffle);
                var shuffleRow = new DockPanel { Margin=new Thickness(0,4,0,0) };
                DockPanel.SetDock(_shuffle,Dock.Right); shuffleRow.Children.Add(_shuffle);
                var label = Label(title,14,false); label.Foreground=owner.Foreground;
                label.Margin=new Thickness(0); label.VerticalAlignment=VerticalAlignment.Center;
                shuffleRow.Children.Add(label); panel.Children.Add(shuffleRow);
                _add.Click += delegate { Add(state); };
                _remove.Click += delegate { Remove(); };
                _clear.Click += delegate {
                    _paths.Clear(); Refresh(); SetStatus(""); _owner.QueuePreview();
                };
                _list.SelectionChanged += delegate { _remove.IsEnabled = _list.SelectedItems.Count > 0; };
                _shuffle.Click += delegate { _owner.QueuePreview(); };
                _primary.LostKeyboardFocus += delegate { Normalize(); };
                Normalize(false);
            }

            private static Button SmallButton(string caption, string name)
            {
                var button = Button(caption, false);
                button.Padding = new Thickness(8, 4, 8, 4);
                button.Margin = new Thickness(0, 0, 5, 0);
                button.IsEnabledChanged += delegate {
                    button.Foreground = BrushOf(button.IsEnabled ? "#F5F5F5" : "#8F8F93");
                    button.Opacity = button.IsEnabled ? 1 : 0.65;
                };
                AutomationProperties.SetName(button, name);
                return button;
            }

            private static string Key(string path)
            {
                try { return Path.GetFullPath(path); }
                catch (ArgumentException) { return path; }
                catch (NotSupportedException) { return path; }
                catch (PathTooLongException) { return path; }
            }

            public void GetPaths(out string primary, out string[] extras)
            {
                primary = (_primary.Text ?? "").Trim();
                var result = new List<string>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (primary.Length > 0) seen.Add(Key(primary));
                foreach (string value in _paths) {
                    string path = (value ?? "").Trim();
                    if (path.Length == 0 || !seen.Add(Key(path))) continue;
                    if (primary.Length == 0) primary = path;
                    else if (result.Count < MaxIconsPerState - 1) result.Add(path);
                }
                extras = result.ToArray();
            }

            public void Normalize() { Normalize(true); }

            private void Normalize(bool notify)
            {
                string primary;
                string[] extras;
                GetPaths(out primary, out extras);
                bool changed = _primary.Text != primary || _paths.Count != extras.Length;
                if (!changed) {
                    for (int i = 0; i < extras.Length; ++i)
                        if (_paths[i] != extras[i]) { changed = true; break; }
                }
                if (changed) {
                    _primary.Text = primary;
                    _paths.Clear(); _paths.AddRange(extras);
                }
                Refresh();
                if (changed && notify) _owner.QueuePreview();
            }

            private void Refresh()
            {
                _list.Items.Clear();
                foreach (string path in _paths) {
                    string filename;
                    try { filename = Path.GetFileName(path); }
                    catch (ArgumentException) { filename = path; }
                    var item = new ListBoxItem {
                        Content = new TextBlock { Text = filename, TextTrimming = TextTrimming.CharacterEllipsis },
                        ToolTip = path, Tag = path
                    };
                    AutomationProperties.SetName(item, filename);
                    AutomationProperties.SetHelpText(item, path);
                    _list.Items.Add(item);
                }
                _list.Visibility = _paths.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
                int count = _paths.Count + (String.IsNullOrWhiteSpace(_primary.Text) ? 0 : 1);
                _caption.Text = count == 0 ? "Add up to 12 GIFs to a playlist." : "Playlist   ·   " + count + " of " + MaxIconsPerState;
                _add.IsEnabled = count < MaxIconsPerState;
                _remove.Visibility = _clear.Visibility = _paths.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
                _remove.IsEnabled = false;
                _clear.IsEnabled = _paths.Count > 0;
                _shuffle.IsEnabled = _paths.Count > 0;
            }

            private void SetStatus(string text)
            {
                _status.Text = text;
                _status.Visibility = String.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
            }

            private void Add(string state)
            {
                var dialog = new OpenFileDialog {
                    Title = "Add " + state.ToLowerInvariant() + " GIFs",
                    Filter = "GIF images|*.gif", Multiselect = true, CheckFileExists = true
                };
                if (dialog.ShowDialog(_owner) != true) return;
                Normalize(false);
                string primary = (_primary.Text ?? "").Trim();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (primary.Length > 0) seen.Add(Key(primary));
                foreach (string path in _paths) seen.Add(Key(path));
                int added = 0, duplicate = 0, overLimit = 0;
                foreach (string path in dialog.FileNames) {
                    if (!String.Equals(Path.GetExtension(path), ".gif", StringComparison.OrdinalIgnoreCase)) continue;
                    if (seen.Contains(Key(path))) { duplicate++; continue; }
                    if (seen.Count >= MaxIconsPerState) { overLimit++; continue; }
                    seen.Add(Key(path));
                    if (primary.Length == 0) primary = path;
                    else _paths.Add(path);
                    added++;
                }
                if (_primary.Text != primary) _primary.Text = primary;
                Refresh();
                string message = "";
                if (duplicate > 0) message = duplicate + " duplicate(s) skipped. ";
                if (overLimit > 0) message += overLimit + " exceeded the limit of " + MaxIconsPerState + ".";
                SetStatus(message.Trim());
                if (added > 0) _owner.QueuePreview();
            }

            private void Remove()
            {
                var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (ListBoxItem item in _list.SelectedItems) selected.Add((string)item.Tag);
                if (selected.Count == 0) return;
                _paths.RemoveAll(delegate(string path) { return selected.Contains(path); });
                Refresh(); SetStatus(""); _owner.QueuePreview();
            }
        }
    }
}
