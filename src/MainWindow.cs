using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;

namespace MicMixer
{
    internal sealed class MainWindow : Window, IMMNotificationClient
    {
        private readonly AudioMixerEngine _engine = new AudioMixerEngine();
        private readonly UserSettings _settings;

        private List<AudioEndpointInfo> _renderDevices = new List<AudioEndpointInfo>();
        private List<AudioEndpointInfo> _monitorDevices = new List<AudioEndpointInfo>();
        private List<AudioEndpointInfo> _captureDevices = new List<AudioEndpointInfo>();
        private List<AppSourceItem> _allApps = new List<AppSourceItem>();
        private readonly ObservableCollection<AppSourceItem> _filteredApps = new ObservableCollection<AppSourceItem>();

        private IMMDeviceEnumerator _notifyEnumerator;
        private DispatcherTimer _meterTimer;
        private DispatcherTimer _deviceRefreshDebounce;
        private DispatcherTimer _copyResetTimer;
        private WinForms.NotifyIcon _trayIcon;
        private WinForms.ToolStripMenuItem _trayToggleRunItem;
        private WinForms.ToolStripMenuItem _trayToggleAppMuteItem;
        private WinForms.ToolStripMenuItem _trayToggleMicMuteItem;
        private WinForms.ToolStripMenuItem _trayToggleAutoTuneItem;
        private WinForms.ToolStripMenuItem _trayToggleMonitorItem;

        private Ellipse _liveDot;
        private TextBlock _liveStatusText;
        private Button _testMicBtn;

        private RadioButton _modeAppRadio;
        private RadioButton _modeSystemRadio;
        private Grid _appPickerPanel;
        private Border _systemModePanel;
        private TextBox _searchBox;
        private TextBlock _searchPlaceholder;
        private ListBox _appListBox;

        private Slider _appFader;
        private TextBlock _appGainText;
        private TextBlock _duckText;
        private Button _appMutePad;
        private SegmentedMeter _appMeter;

        private Slider _micFader;
        private TextBlock _micGainText;
        private Button _micMutePad;
        private SegmentedMeter _micMeter;

        private TextBlock _masterPeakText;
        private TextBlock _clipText;
        private SegmentedMeter _masterMeter;

        private CheckBox _duckCheck;
        private CheckBox _gateCheck;
        private CheckBox _monoMicCheck;

        private ToggleButton _autoTuneToggle;
        private Button _autoTuneExpandBtn;
        private FrameworkElement _autoTuneBody;
        private TextBlock _autoTuneNoteText;
        private PitchCorrectionMeter _autoTunePitchMeter;
        private ComboBox _autoTuneKeyCombo;
        private ComboBox _autoTuneScaleCombo;
        private Slider _autoTuneRetuneSlider;
        private TextBlock _autoTuneRetuneText;
        private Slider _autoTuneAmountSlider;
        private TextBlock _autoTuneAmountText;
        private Slider _autoTuneHumanizeSlider;
        private TextBlock _autoTuneHumanizeText;
        private Slider _autoTuneTransposeSlider;
        private TextBlock _autoTuneTransposeText;
        private Slider _autoTuneFormantSlider;
        private TextBlock _autoTuneFormantText;
        private Slider _autoTuneMixSlider;
        private TextBlock _autoTuneMixText;
        private readonly List<Button> _autoTunePresetBtns = new List<Button>();
        private bool _suppressAutoTuneEvents;
        private bool _autoTuneExpanded = true;

        private ToggleButton _monitorToggle;
        private ComboBox _monitorDeviceCombo;
        private Slider _monitorVolSlider;
        private TextBlock _monitorVolText;
        private bool _suppressMonitorToggleEvents;

        private ComboBox _realMicCombo;
        private ComboBox _virtualMicCombo;
        private Ellipse _routeDot;
        private TextBlock _routeHintText;
        private Button _copyMicNameBtn;
        private Button _downloadVbCableBtn;

        private TextBlock _transportPatchText;
        private Button _startStopBtn;

        private bool _suppressSelectionEvents;
        private bool _isTestingLoopback;
        private string _currentCallMicName;

        public MainWindow()
        {
            _settings = SettingsStore.Load();
            LoadEmbeddedStyles();

            Title = "MicMixer";
            Width = 1040;
            Height = 918;
            MinWidth = 900;
            MinHeight = 680;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = BrushRes("BgCanvas");
            Foreground = BrushRes("TextPrimary");
            FontFamily = new FontFamily("Segoe UI");
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;

            try
            {
                var icoStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("MicMixer.app.ico");
                if (icoStream != null)
                {
                    var dec = new System.Windows.Media.Imaging.IconBitmapDecoder(
                        icoStream,
                        System.Windows.Media.Imaging.BitmapCreateOptions.None,
                        System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                    if (dec.Frames.Count > 0) Icon = dec.Frames[0];
                }
            }
            catch { }

            Content = BuildShell();

            SourceInitialized += OnSourceInitialized;
            Loaded += OnLoaded;
            Closing += OnWindowClosing;

            _engine.StatusError += OnEngineError;
            _engine.TargetAppExited += OnTargetAppExited;

            SetupTrayIcon();
        }

        private void LoadEmbeddedStyles()
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("MicMixer.UiStyles.xaml"))
            {
                if (s != null)
                {
                    var dict = (ResourceDictionary)XamlReader.Load(s);
                    Resources.MergedDictionaries.Add(dict);
                }
            }
        }

        private Brush BrushRes(string key) => (Brush)FindResource(key);
        private Style StyleRes(string key) => (Style)FindResource(key);

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                int dark = 1;
                NativeMethods.DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
            }
            catch { }
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            ApplyLoadedSettingsToUi();
            RefreshAudioDevices(preserveSelection: false);
            RefreshApplications();
            RegisterDeviceWatcher();

            _meterTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(33)
            };
            _meterTimer.Tick += OnMeterTick;
            _meterTimer.Start();
        }

        private void ApplyLoadedSettingsToUi()
        {
            _appFader.Value = _settings.AppVolumePercent;
            _micFader.Value = _settings.MicVolumePercent;
            _appGainText.Text = FormatGainReadout(_settings.AppVolumePercent);
            _micGainText.Text = FormatGainReadout(_settings.MicVolumePercent);
            _duckCheck.IsChecked = _settings.AutoDuck;
            _gateCheck.IsChecked = _settings.NoiseGate;
            _monoMicCheck.IsChecked = _settings.ForceMonoMic;

            _engine.AppVolume = _settings.AppVolumePercent / 100f;
            _engine.MicVolume = _settings.MicVolumePercent / 100f;
            _engine.AutoDuckEnabled = _settings.AutoDuck;
            _engine.NoiseGateEnabled = _settings.NoiseGate;
            _engine.ForceMonoMic = _settings.ForceMonoMic;
            _monitorVolSlider.Value = Math.Max(0, Math.Min(150, _settings.MonitorVolumePercent));
            _monitorVolText.Text = _settings.MonitorVolumePercent + "%";
            _engine.MonitorVolume = _settings.MonitorVolumePercent / 100f;
            ApplyAutoTuneSettingsToUi();
        }

        private void ApplyAutoTuneSettingsToUi()
        {
            _suppressAutoTuneEvents = true;
            try
            {
                _autoTuneToggle.IsChecked = _settings.AutoTuneEnabled;
                _autoTuneKeyCombo.SelectedIndex = Math.Max(0, Math.Min(AutoTuneProcessor.KeyNames.Length - 1, _settings.AutoTuneKey));
                _autoTuneScaleCombo.SelectedIndex = Math.Max(0, Math.Min(AutoTuneProcessor.ScaleNames.Length - 1, _settings.AutoTuneScale));
                _autoTuneRetuneSlider.Value = Math.Max(0, Math.Min(100, _settings.AutoTuneRetuneMs));
                _autoTuneAmountSlider.Value = Math.Max(0, Math.Min(100, _settings.AutoTuneAmountPercent));
                _autoTuneHumanizeSlider.Value = Math.Max(0, Math.Min(100, _settings.AutoTuneHumanizePercent));
                _autoTuneTransposeSlider.Value = Math.Max(-12, Math.Min(12, _settings.AutoTuneTransposeSemitones));
                _autoTuneFormantSlider.Value = Math.Max(-30, Math.Min(35, _settings.AutoTuneFormantPercent));
                _autoTuneMixSlider.Value = Math.Max(0, Math.Min(100, _settings.AutoTuneMixPercent));
            }
            finally
            {
                _suppressAutoTuneEvents = false;
            }
            SyncAutoTuneToEngineAndLabels();
        }

        private void SyncAutoTuneToEngineAndLabels()
        {
            bool enabled = _autoTuneToggle.IsChecked == true;
            int key = Math.Max(0, _autoTuneKeyCombo.SelectedIndex);
            int scale = Math.Max(0, _autoTuneScaleCombo.SelectedIndex);
            int retune = (int)Math.Round(_autoTuneRetuneSlider.Value);
            int amount = (int)Math.Round(_autoTuneAmountSlider.Value);
            int humanize = (int)Math.Round(_autoTuneHumanizeSlider.Value);
            int transpose = (int)Math.Round(_autoTuneTransposeSlider.Value);
            int formant = (int)Math.Round(_autoTuneFormantSlider.Value);
            int mix = (int)Math.Round(_autoTuneMixSlider.Value);

            _settings.AutoTuneEnabled = enabled;
            _settings.AutoTuneKey = key;
            _settings.AutoTuneScale = scale;
            _settings.AutoTuneRetuneMs = retune;
            _settings.AutoTuneAmountPercent = amount;
            _settings.AutoTuneHumanizePercent = humanize;
            _settings.AutoTuneTransposeSemitones = transpose;
            _settings.AutoTuneFormantPercent = formant;
            _settings.AutoTuneMixPercent = mix;

            _engine.AutoTuneEnabled = enabled;
            _engine.AutoTuneKey = key;
            _engine.AutoTuneScale = scale;
            _engine.AutoTuneRetuneMs = retune;
            _engine.AutoTuneAmount = amount / 100f;
            _engine.AutoTuneHumanize = humanize / 100f;
            _engine.AutoTuneTransposeSemitones = transpose;
            _engine.AutoTuneFormantShift = formant / 100f;
            _engine.AutoTuneMix = mix / 100f;

            _autoTuneToggle.Content = enabled ? "Đang bật" : "Đang tắt";
            _autoTuneBody.Opacity = enabled ? 1.0 : 0.72;
            if (!enabled)
            {
                _autoTuneNoteText.Text = "-- → --";
                _autoTuneNoteText.Foreground = BrushRes("TextMuted");
                _autoTunePitchMeter.Reset();
            }

            string retuneTag = retune <= 3 ? " (Robot)" : (retune <= 25 ? " (Nhanh)" : (retune <= 55 ? " (Vừa)" : " (Tự nhiên)"));
            _autoTuneRetuneText.Text = retune + " ms" + retuneTag;
            _autoTuneAmountText.Text = amount + "%";
            _autoTuneHumanizeText.Text = humanize + "%";
            _autoTuneTransposeText.Text = (transpose > 0 ? "+" : "") + transpose + " st";
            string formantTag = formant >= 24 ? " (Nữ cao)" : (formant >= 10 ? " (Nữ)" : (formant <= -8 ? " (Trầm)" : " (Gốc)"));
            _autoTuneFormantText.Text = (formant > 0 ? "+" : "") + formant + "%" + formantTag;
            _autoTuneMixText.Text = mix + "%";

            if (_trayToggleAutoTuneItem != null)
                _trayToggleAutoTuneItem.Text = enabled ? "Tắt Auto-Tune" : "Bật Auto-Tune";

            UpdatePresetHighlights(retune, amount, humanize, transpose, formant, mix);
            UpdateTransportPatchSummary();
        }

        private static string FormatGainReadout(int percent)
        {
            if (percent <= 0)
                return "  0%   -∞ dB";
            double db = 20.0 * Math.Log10(percent / 100.0);
            string sign = db >= 0.05 ? "+" : (db <= -0.05 ? "-" : " ");
            return string.Format("{0,3}%  {1}{2:0.0} dB", percent, sign, Math.Abs(db));
        }

        private UIElement BuildShell()
        {
            var root = new Grid();
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(304) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var rail = BuildSourceRail();
            Grid.SetColumn(rail, 0);
            root.Children.Add(rail);

            var desk = BuildStudioDesk();
            Grid.SetColumn(desk, 1);
            root.Children.Add(desk);

            return root;
        }

        private Border BuildSourceRail()
        {
            var rail = new Border
            {
                Background = BrushRes("BgRail"),
                BorderBrush = BrushRes("Hairline"),
                BorderThickness = new Thickness(0, 0, 1, 0),
                Padding = new Thickness(16)
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var head = new Grid { Height = 28, Margin = new Thickness(0, 0, 0, 12) };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            head.Children.Add(new TextBlock
            {
                Text = "Nguồn âm thanh",
                FontSize = 13,
                FontWeight = FontWeights.Medium,
                Foreground = BrushRes("TextPrimary"),
                VerticalAlignment = VerticalAlignment.Center
            });

            var refreshBtn = new Button
            {
                Style = StyleRes("IconButton"),
                ToolTip = "Làm mới danh sách ứng dụng",
                Content = CreateLineIcon("M 13.5,8 A 5.5,5.5 0 1 1 11.9,4.1 M 13.5,2.5 L 13.5,5.5 L 10.5,5.5", 16)
            };
            refreshBtn.Click += (s, e) => RefreshApplications();
            Grid.SetColumn(refreshBtn, 1);
            head.Children.Add(refreshBtn);
            Grid.SetRow(head, 0);
            grid.Children.Add(head);

            var segWrap = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(22, 22, 24)),
                BorderBrush = BrushRes("Hairline"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(3),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var segGrid = new Grid();
            segGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            segGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _modeAppRadio = new RadioButton { Content = "Ứng dụng", Style = StyleRes("ModeTabRadio"), IsChecked = true, GroupName = "SrcMode" };
            _modeSystemRadio = new RadioButton { Content = "Toàn máy", Style = StyleRes("ModeTabRadio"), GroupName = "SrcMode" };
            _modeAppRadio.Checked += OnCaptureModeChanged;
            _modeSystemRadio.Checked += OnCaptureModeChanged;

            Grid.SetColumn(_modeAppRadio, 0);
            Grid.SetColumn(_modeSystemRadio, 1);
            segGrid.Children.Add(_modeAppRadio);
            segGrid.Children.Add(_modeSystemRadio);
            segWrap.Child = segGrid;
            Grid.SetRow(segWrap, 1);
            grid.Children.Add(segWrap);

            _appPickerPanel = new Grid();
            _appPickerPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _appPickerPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var searchWrap = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            _searchBox = new TextBox { Style = StyleRes("SearchTextBox") };
            _searchBox.TextChanged += (s, e) =>
            {
                _searchPlaceholder.Visibility = string.IsNullOrEmpty(_searchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
                ApplyAppFilter();
            };

            var searchIcon = CreateLineIcon("M 7.2,2.5 A 4.7,4.7 0 1 0 7.2,11.9 A 4.7,4.7 0 1 0 7.2,2.5 Z M 10.7,10.7 L 13.8,13.8", 14);
            searchIcon.Margin = new Thickness(9, 0, 0, 0);
            searchIcon.HorizontalAlignment = HorizontalAlignment.Left;
            searchIcon.VerticalAlignment = VerticalAlignment.Center;
            searchIcon.IsHitTestVisible = false;

            _searchPlaceholder = new TextBlock
            {
                Text = "Tìm ứng dụng",
                FontSize = 12,
                Foreground = BrushRes("TextMuted"),
                Margin = new Thickness(30, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };

            searchWrap.Children.Add(_searchBox);
            searchWrap.Children.Add(searchIcon);
            searchWrap.Children.Add(_searchPlaceholder);
            Grid.SetRow(searchWrap, 0);
            _appPickerPanel.Children.Add(searchWrap);

            _appListBox = new ListBox
            {
                ItemsSource = _filteredApps,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(0),
                ItemTemplate = BuildAppRowTemplate(),
                ItemContainerStyle = BuildAppRowContainerStyle()
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(_appListBox, ScrollBarVisibility.Disabled);
            Grid.SetRow(_appListBox, 1);
            _appPickerPanel.Children.Add(_appListBox);

            Grid.SetRow(_appPickerPanel, 2);
            grid.Children.Add(_appPickerPanel);

            _systemModePanel = new Border
            {
                Visibility = Visibility.Collapsed,
                Background = new SolidColorBrush(Color.FromRgb(22, 22, 24)),
                BorderBrush = BrushRes("Hairline"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12),
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 4, 0, 0),
                Child = new TextBlock
                {
                    Text = "Thu toàn bộ âm thanh đang phát trên máy (trừ MicMixer). Khi đang gọi điện, chế độ Ứng dụng sẽ giúp tránh vọng lại giọng người đối thoại.",
                    FontSize = 12,
                    Foreground = BrushRes("TextSecondary"),
                    TextWrapping = TextWrapping.Wrap,
                    LineHeight = 18
                }
            };
            Grid.SetRow(_systemModePanel, 2);
            grid.Children.Add(_systemModePanel);

            var note = new TextBlock
            {
                Text = "Âm thanh ứng dụng vẫn phát bình thường ra loa",
                FontSize = 12,
                Foreground = BrushRes("TextMuted"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 12, 0, 0)
            };
            Grid.SetRow(note, 3);
            grid.Children.Add(note);

            rail.Child = grid;
            return rail;
        }

        private Style BuildAppRowContainerStyle()
        {
            var style = new Style(typeof(ListBoxItem));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
            style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 0, 4, 4)));
            style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            style.Setters.Add(new Setter(UIElement.FocusableProperty, false));
            style.Setters.Add(new EventSetter(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnAppRowClick)));

            var tpl = new ControlTemplate(typeof(ListBoxItem));
            tpl.VisualTree = new FrameworkElementFactory(typeof(ContentPresenter));
            style.Setters.Add(new Setter(Control.TemplateProperty, tpl));
            return style;
        }

        private void OnAppRowClick(object sender, MouseButtonEventArgs e)
        {
            if (sender is ListBoxItem lbi && lbi.DataContext is AppSourceItem item)
            {
                item.IsSelected = !item.IsSelected;
                UpdateSelectionAndEngine();
                e.Handled = true;
            }
        }

        private DataTemplate BuildAppRowTemplate()
        {
            const string xaml = @"
<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
              xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
    <Border x:Name='RowBd' Height='48' Background='Transparent' BorderBrush='Transparent'
            BorderThickness='1' CornerRadius='8' Padding='8,0,10,0' Cursor='Hand'>
        <Grid>
            <Grid.ColumnDefinitions>
                <ColumnDefinition Width='24'/>
                <ColumnDefinition Width='28'/>
                <ColumnDefinition Width='*'/>
                <ColumnDefinition Width='Auto'/>
            </Grid.ColumnDefinitions>

            <Border x:Name='ChkBox' Grid.Column='0' Width='16' Height='16' CornerRadius='4'
                    Background='#141416' BorderBrush='#28FFFFFF' BorderThickness='1'
                    HorizontalAlignment='Left' VerticalAlignment='Center'>
                <Path x:Name='ChkMark' Data='M 3.5,8 L 6.5,11 L 12.5,4.5'
                      Stroke='#141415' StrokeThickness='1.8' StrokeStartLineCap='Round'
                      StrokeEndLineCap='Round' StrokeLineJoin='Round' Visibility='Collapsed'/>
            </Border>

            <Image Grid.Column='1' Source='{Binding Icon}' Width='20' Height='20'
                   HorizontalAlignment='Left' VerticalAlignment='Center'
                   RenderOptions.BitmapScalingMode='HighQuality'/>

            <StackPanel Grid.Column='2' VerticalAlignment='Center' Margin='0,0,8,0'>
                <TextBlock x:Name='TitleTxt' Text='{Binding PrimaryTitle}' FontSize='12.5' FontWeight='Normal'
                           Foreground='#D8D8DC' TextTrimming='CharacterEllipsis'/>
                <TextBlock Text='{Binding Subtitle}' FontFamily='Consolas' FontSize='11'
                           Foreground='#7E7E85' TextTrimming='CharacterEllipsis' Margin='0,1,0,0'/>
            </StackPanel>

            <Ellipse x:Name='PlayDot' Grid.Column='3' Width='6' Height='6' Fill='#4CC38A'
                     VerticalAlignment='Center' Visibility='Collapsed' ToolTip='Đang phát âm thanh'/>
        </Grid>
    </Border>
    <DataTemplate.Triggers>
        <DataTrigger Binding='{Binding ShowPlayingBadge}' Value='True'>
            <Setter TargetName='PlayDot' Property='Visibility' Value='Visible'/>
        </DataTrigger>
        <Trigger Property='IsMouseOver' Value='True'>
            <Setter TargetName='RowBd' Property='Background' Value='#1A1A1E'/>
        </Trigger>
        <DataTrigger Binding='{Binding IsSelected}' Value='True'>
            <Setter TargetName='RowBd' Property='Background' Value='#222226'/>
            <Setter TargetName='RowBd' Property='BorderBrush' Value='#20FFFFFF'/>
            <Setter TargetName='TitleTxt' Property='Foreground' Value='#EDEDED'/>
            <Setter TargetName='TitleTxt' Property='FontWeight' Value='Medium'/>
            <Setter TargetName='ChkBox' Property='Background' Value='#EDEDED'/>
            <Setter TargetName='ChkBox' Property='BorderBrush' Value='#EDEDED'/>
            <Setter TargetName='ChkMark' Property='Visibility' Value='Visible'/>
        </DataTrigger>
    </DataTemplate.Triggers>
</DataTemplate>";
            return (DataTemplate)XamlReader.Parse(xaml);
        }

        private UIElement BuildStudioDesk()
        {
            var desk = new Grid { Margin = new Thickness(24, 16, 24, 18) };
            desk.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            desk.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            desk.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var topBar = BuildTopBar();
            Grid.SetRow(topBar, 0);
            desk.Children.Add(topBar);

            var deskScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(0, 0, 2, 0)
            };
            var deskStack = new StackPanel();
            deskStack.Children.Add(BuildConsoleCard());
            deskStack.Children.Add(BuildAutoTuneCard());
            deskStack.Children.Add(BuildRoutingCard());
            deskScroll.Content = deskStack;

            Grid.SetRow(deskScroll, 1);
            desk.Children.Add(deskScroll);

            var transport = BuildTransportBar();
            Grid.SetRow(transport, 2);
            desk.Children.Add(transport);

            return desk;
        }

        private UIElement BuildTopBar()
        {
            var bar = new Grid { Height = 32, Margin = new Thickness(0, 0, 0, 10) };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var brandMark = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 2,11 L 2,5 M 6,14 L 6,2 M 10,12 L 10,4 M 14,9 L 14,7"),
                Stroke = BrushRes("TextPrimary"),
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Width = 16,
                Height = 16,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            left.Children.Add(brandMark);

            left.Children.Add(new TextBlock
            {
                Text = "MicMixer",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushRes("TextPrimary"),
                VerticalAlignment = VerticalAlignment.Center
            });

            left.Children.Add(new Border
            {
                Width = 1,
                Height = 14,
                Background = BrushRes("Hairline"),
                Margin = new Thickness(12, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center
            });

            _liveDot = new Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = BrushRes("TextMuted"),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            _liveStatusText = new TextBlock
            {
                Text = "Đang nghỉ",
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                Foreground = BrushRes("TextMuted"),
                VerticalAlignment = VerticalAlignment.Center
            };
            left.Children.Add(_liveDot);
            left.Children.Add(_liveStatusText);

            Grid.SetColumn(left, 0);
            bar.Children.Add(left);

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            _testMicBtn = new Button
            {
                Content = "Kiểm tra mic ảo",
                Style = StyleRes("TextActionButton"),
                Margin = new Thickness(0, 0, 4, 0)
            };
            _testMicBtn.Click += OnTestVirtualMicClick;
            right.Children.Add(_testMicBtn);

            var winSoundBtn = new Button
            {
                Content = "Âm thanh Windows",
                Style = StyleRes("TextActionButton"),
                Margin = new Thickness(0, 0, 4, 0)
            };
            winSoundBtn.Click += (s, e) =>
            {
                try { Process.Start(new ProcessStartInfo("control.exe", "mmsys.cpl,,1") { UseShellExecute = true }); }
                catch { }
            };
            right.Children.Add(winSoundBtn);

            var guideBtn = new Button
            {
                Content = "Hướng dẫn",
                Style = StyleRes("TextActionButton")
            };
            guideBtn.Click += OnShowGuideClick;
            right.Children.Add(guideBtn);

            Grid.SetColumn(right, 1);
            bar.Children.Add(right);

            return bar;
        }

        private Border BuildConsoleCard()
        {
            var card = new Border
            {
                Background = BrushRes("BgCard"),
                BorderBrush = BrushRes("Hairline"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(18, 12, 18, 12)
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var head = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            head.Children.Add(new TextBlock
            {
                Text = "Bàn trộn",
                FontSize = 13,
                FontWeight = FontWeights.Medium,
                Foreground = BrushRes("TextSecondary")
            });

            var refScale = new TextBlock
            {
                Text = "0 dB = 100%",
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11,
                Foreground = BrushRes("TextMuted")
            };
            Grid.SetColumn(refScale, 1);
            head.Children.Add(refScale);
            Grid.SetRow(head, 0);
            grid.Children.Add(head);

            var body = new StackPanel { VerticalAlignment = VerticalAlignment.Top };

            body.Children.Add(BuildChannelStrip(
                label: "Âm thanh ứng dụng",
                initialValue: 85,
                out _appFader,
                out _appGainText,
                out _appMutePad,
                out _appMeter,
                out _duckText,
                muteTooltip: "Tắt tiếng ứng dụng"));

            _appFader.ValueChanged += (s, e) =>
            {
                int pct = (int)Math.Round(_appFader.Value);
                _appGainText.Text = FormatGainReadout(pct);
                _engine.AppVolume = pct / 100f;
                _settings.AppVolumePercent = pct;
            };
            _appMutePad.Click += OnToggleAppMute;

            body.Children.Add(new Border { Height = 10 });

            TextBlock unusedDuck;
            body.Children.Add(BuildChannelStrip(
                label: "Micro của bạn",
                initialValue: 100,
                out _micFader,
                out _micGainText,
                out _micMutePad,
                out _micMeter,
                out unusedDuck,
                muteTooltip: "Tắt tiếng micro"));

            _micFader.ValueChanged += (s, e) =>
            {
                int pct = (int)Math.Round(_micFader.Value);
                _micGainText.Text = FormatGainReadout(pct);
                _engine.MicVolume = pct / 100f;
                _settings.MicVolumePercent = pct;
            };
            _micMutePad.Click += OnToggleMicMute;

            body.Children.Add(new Border
            {
                Height = 1,
                Background = BrushRes("Hairline"),
                Margin = new Thickness(0, 10, 0, 10)
            });

            body.Children.Add(BuildMasterBusStrip());

            Grid.SetRow(body, 1);
            grid.Children.Add(body);

            var dspWrap = new Border
            {
                BorderBrush = BrushRes("Hairline"),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(0, 10, 0, 0),
                Margin = new Thickness(0, 10, 0, 0)
            };

            var dspRow = new StackPanel { Orientation = Orientation.Horizontal };
            _duckCheck = new CheckBox
            {
                Content = "Tự giảm nhạc khi nói",
                Style = StyleRes("HardwareCheckBox"),
                Margin = new Thickness(0, 0, 20, 0),
                ToolTip = "Tự động hạ nhạc ứng dụng khi bạn cất tiếng nói"
            };
            _duckCheck.Checked += (s, e) => { _engine.AutoDuckEnabled = true; _settings.AutoDuck = true; };
            _duckCheck.Unchecked += (s, e) => { _engine.AutoDuckEnabled = false; _settings.AutoDuck = false; };

            _gateCheck = new CheckBox
            {
                Content = "Lọc tạp âm nền",
                Style = StyleRes("HardwareCheckBox"),
                Margin = new Thickness(0, 0, 20, 0),
                ToolTip = "Ngắt tiếng quạt hoặc tạp âm nền nhẹ khi bạn im lặng"
            };
            _gateCheck.Checked += (s, e) => { _engine.NoiseGateEnabled = true; _settings.NoiseGate = true; };
            _gateCheck.Unchecked += (s, e) => { _engine.NoiseGateEnabled = false; _settings.NoiseGate = false; };

            _monoMicCheck = new CheckBox
            {
                Content = "Gộp mic mono",
                Style = StyleRes("HardwareCheckBox"),
                IsChecked = true,
                ToolTip = "Đảm bảo giọng nói phát đều cả 2 kênh trái và phải"
            };
            _monoMicCheck.Checked += (s, e) => { _engine.ForceMonoMic = true; _settings.ForceMonoMic = true; };
            _monoMicCheck.Unchecked += (s, e) => { _engine.ForceMonoMic = false; _settings.ForceMonoMic = false; };

            dspRow.Children.Add(_duckCheck);
            dspRow.Children.Add(_gateCheck);
            dspRow.Children.Add(_monoMicCheck);
            dspWrap.Child = dspRow;

            Grid.SetRow(dspWrap, 2);
            grid.Children.Add(dspWrap);

            card.Child = grid;
            return card;
        }

        private StackPanel BuildChannelStrip(
            string label,
            int initialValue,
            out Slider fader,
            out TextBlock gainReadout,
            out Button mutePad,
            out SegmentedMeter meter,
            out TextBlock statusTag,
            string muteTooltip)
        {
            var strip = new StackPanel();

            var topRow = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(116) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });

            topRow.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 13,
                FontWeight = FontWeights.Medium,
                Foreground = BrushRes("TextPrimary"),
                VerticalAlignment = VerticalAlignment.Center
            });

            statusTag = new TextBlock
            {
                Text = "Đang hạ nhạc",
                FontSize = 11,
                FontFamily = new FontFamily("Consolas"),
                Foreground = BrushRes("SignalAmber"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0),
                Visibility = Visibility.Collapsed
            };
            Grid.SetColumn(statusTag, 1);
            topRow.Children.Add(statusTag);

            gainReadout = new TextBlock
            {
                Text = FormatGainReadout(initialValue),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                Foreground = BrushRes("TextSecondary"),
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(gainReadout, 2);
            topRow.Children.Add(gainReadout);
            strip.Children.Add(topRow);

            var ctrlRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            ctrlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ctrlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            ctrlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });

            fader = new Slider
            {
                Style = StyleRes("ConsoleFader"),
                Minimum = 0,
                Maximum = 200,
                Value = initialValue
            };
            Grid.SetColumn(fader, 0);
            ctrlRow.Children.Add(fader);

            mutePad = new Button
            {
                Content = "M",
                Style = StyleRes("MuteKeycap"),
                ToolTip = muteTooltip
            };
            Grid.SetColumn(mutePad, 2);
            ctrlRow.Children.Add(mutePad);
            strip.Children.Add(ctrlRow);

            var meterRow = new Grid();
            meterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            meterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });

            meter = new SegmentedMeter(isStereo: false, segmentCount: 44);
            Grid.SetColumn(meter, 0);
            meterRow.Children.Add(meter);
            strip.Children.Add(meterRow);

            return strip;
        }

        private StackPanel BuildMasterBusStrip()
        {
            var panel = new StackPanel();

            var topRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(new TextBlock
            {
                Text = "Đầu ra tổng",
                FontSize = 13,
                FontWeight = FontWeights.Medium,
                Foreground = BrushRes("TextPrimary")
            });
            left.Children.Add(new TextBlock
            {
                Text = "L / R",
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11,
                Foreground = BrushRes("TextMuted"),
                Margin = new Thickness(8, 1, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            Grid.SetColumn(left, 0);
            topRow.Children.Add(left);

            _clipText = new TextBlock
            {
                Text = "Giới hạn đỉnh",
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11,
                Foreground = BrushRes("SignalRed"),
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            Grid.SetColumn(_clipText, 1);
            topRow.Children.Add(_clipText);

            _masterPeakText = new TextBlock
            {
                Text = "-∞ dB",
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                Foreground = BrushRes("TextSecondary"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_masterPeakText, 2);
            topRow.Children.Add(_masterPeakText);
            panel.Children.Add(topRow);

            _masterMeter = new SegmentedMeter(isStereo: true, segmentCount: 52);
            panel.Children.Add(_masterMeter);

            var ruler = new Grid { Margin = new Thickness(2, 4, 2, 0) };
            ruler.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ruler.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ruler.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ruler.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.5, GridUnitType.Star) });
            ruler.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.5, GridUnitType.Star) });

            AddRulerTick(ruler, 0, "-48", HorizontalAlignment.Left);
            AddRulerTick(ruler, 1, "-36", HorizontalAlignment.Left);
            AddRulerTick(ruler, 2, "-24", HorizontalAlignment.Left);
            AddRulerTick(ruler, 3, "-12", HorizontalAlignment.Left);
            AddRulerTick(ruler, 4, "-6", HorizontalAlignment.Left);
            AddRulerTick(ruler, 4, "0 dB", HorizontalAlignment.Right);

            panel.Children.Add(ruler);
            return panel;
        }

        private void AddRulerTick(Grid ruler, int col, string text, HorizontalAlignment align)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 10.5,
                Foreground = BrushRes("TextMuted"),
                HorizontalAlignment = align
            };
            Grid.SetColumn(tb, col);
            ruler.Children.Add(tb);
        }

        private DataTemplate BuildDeviceComboTemplate()
        {
            const string xaml = @"
<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>
    <TextBlock Text='{Binding DisplayLabel}' TextTrimming='CharacterEllipsis' VerticalAlignment='Center'/>
</DataTemplate>";
            return (DataTemplate)XamlReader.Parse(xaml);
        }

        private Border BuildAutoTuneCard()
        {
            var card = new Border
            {
                Background = BrushRes("BgCard"),
                BorderBrush = BrushRes("Hairline"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(18, 12, 18, 12),
                Margin = new Thickness(0, 10, 0, 0)
            };

            var root = new StackPanel();

            var header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var title = new TextBlock
            {
                Text = "Auto-Tune",
                FontSize = 13,
                FontWeight = FontWeights.Medium,
                Foreground = BrushRes("TextSecondary"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };
            Grid.SetColumn(title, 0);
            header.Children.Add(title);

            _autoTuneToggle = new ToggleButton
            {
                Content = "Đang tắt",
                Style = StyleRes("AutoTunePowerToggle"),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Bật hoặc tắt hiệu ứng Auto-Tune / đổi giọng trực tiếp cho micro"
            };
            _autoTuneToggle.Checked += (s, e) => { if (!_suppressAutoTuneEvents) SyncAutoTuneToEngineAndLabels(); };
            _autoTuneToggle.Unchecked += (s, e) => { if (!_suppressAutoTuneEvents) SyncAutoTuneToEngineAndLabels(); };
            Grid.SetColumn(_autoTuneToggle, 1);
            header.Children.Add(_autoTuneToggle);

            var liveStrip = new Grid
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(16, 0, 12, 0)
            };
            liveStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            liveStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _autoTuneNoteText = new TextBlock
            {
                Text = "-- → --",
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                Foreground = BrushRes("TextMuted"),
                Width = 76,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
                ToolTip = "Nốt giọng đầu vào → nốt mục tiêu sau xử lý"
            };
            Grid.SetColumn(_autoTuneNoteText, 0);
            liveStrip.Children.Add(_autoTuneNoteText);

            _autoTunePitchMeter = new PitchCorrectionMeter
            {
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Độ kéo cao độ theo thời gian thực (trái: hạ nốt, phải: nâng nốt)"
            };
            Grid.SetColumn(_autoTunePitchMeter, 1);
            liveStrip.Children.Add(_autoTunePitchMeter);

            Grid.SetColumn(liveStrip, 2);
            header.Children.Add(liveStrip);

            _autoTuneExpandBtn = new Button
            {
                Content = "Thu gọn",
                Style = StyleRes("TextActionButton"),
                Padding = new Thickness(8, 3, 8, 3),
                VerticalAlignment = VerticalAlignment.Center
            };
            _autoTuneExpandBtn.Click += (s, e) =>
            {
                _autoTuneExpanded = !_autoTuneExpanded;
                _autoTuneBody.Visibility = _autoTuneExpanded ? Visibility.Visible : Visibility.Collapsed;
                _autoTuneExpandBtn.Content = _autoTuneExpanded ? "Thu gọn" : "Chỉnh Auto-Tune";
            };
            Grid.SetColumn(_autoTuneExpandBtn, 3);
            header.Children.Add(_autoTuneExpandBtn);

            root.Children.Add(header);

            var body = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            _autoTuneBody = body;

            var presetRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            presetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            presetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var presetLbl = new TextBlock
            {
                Text = "Chế độ nhanh",
                FontSize = 11.5,
                Foreground = BrushRes("TextMuted"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            Grid.SetColumn(presetLbl, 0);
            presetRow.Children.Add(presetLbl);

            var presetBar = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _autoTunePresetBtns.Clear();
            AddAutoTunePresetButton(presetBar, "Tự nhiên", 35, 75, 45, 0, 0, 100);
            AddAutoTunePresetButton(presetBar, "Pop / Hát", 15, 95, 20, 0, 0, 100);
            AddAutoTunePresetButton(presetBar, "Rap / Robot", 0, 100, 0, 0, 0, 100);
            AddAutoTunePresetButton(presetBar, "Giọng nữ", 35, 20, 70, 8, 20, 100);
            AddAutoTunePresetButton(presetBar, "Nữ ngọt", 22, 65, 45, 10, 25, 100);
            AddAutoTunePresetButton(presetBar, "Giọng trầm", 22, 80, 35, -4, -14, 100);
            Grid.SetColumn(presetBar, 1);
            presetRow.Children.Add(presetBar);
            body.Children.Add(presetRow);

            var row1 = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
            row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });
            row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var keyPanel = new StackPanel();
            keyPanel.Children.Add(new TextBlock { Text = "Tông (Key)", FontSize = 11.5, Foreground = BrushRes("TextMuted"), Margin = new Thickness(0, 0, 0, 4) });
            _autoTuneKeyCombo = new ComboBox { Style = StyleRes("GraphiteComboBox"), Height = 30, ItemsSource = AutoTuneProcessor.KeyNames };
            _autoTuneKeyCombo.SelectionChanged += (s, e) => { if (!_suppressAutoTuneEvents) SyncAutoTuneToEngineAndLabels(); };
            keyPanel.Children.Add(_autoTuneKeyCombo);
            Grid.SetColumn(keyPanel, 0);
            row1.Children.Add(keyPanel);

            var scalePanel = new StackPanel();
            scalePanel.Children.Add(new TextBlock { Text = "Âm giai (Scale)", FontSize = 11.5, Foreground = BrushRes("TextMuted"), Margin = new Thickness(0, 0, 0, 4) });
            _autoTuneScaleCombo = new ComboBox { Style = StyleRes("GraphiteComboBox"), Height = 30, ItemsSource = AutoTuneProcessor.ScaleNames };
            _autoTuneScaleCombo.SelectionChanged += (s, e) => { if (!_suppressAutoTuneEvents) SyncAutoTuneToEngineAndLabels(); };
            scalePanel.Children.Add(_autoTuneScaleCombo);
            Grid.SetColumn(scalePanel, 2);
            row1.Children.Add(scalePanel);

            var transposeBlock = BuildAutoTuneSliderBlock(
                "Dịch tông (Transpose)", -12, 12, 0, true,
                "Nâng hoặc hạ cao độ giọng theo nửa cung (-12 đến +12). Nhấp đúp để đặt lại 0",
                out _autoTuneTransposeSlider, out _autoTuneTransposeText);
            _autoTuneTransposeSlider.IsSnapToTickEnabled = true;
            _autoTuneTransposeSlider.TickFrequency = 1;
            _autoTuneTransposeSlider.Margin = new Thickness(0, 4, 0, 0);
            _autoTuneTransposeSlider.MouseDoubleClick += (s, e) => _autoTuneTransposeSlider.Value = 0;
            Grid.SetColumn(transposeBlock, 4);
            row1.Children.Add(transposeBlock);
            body.Children.Add(row1);

            var row2 = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var formantBlock = BuildAutoTuneSliderBlock(
                "Âm sắc giọng (Formant)", -30, 35, 0, true,
                "Chỉnh kích thước vòm họng độc lập với cao độ: +18% đến +25% cho chất giọng nữ thật (không bị ré sóc chuột), -10% đến -20% cho giọng trầm ấm. Nhấp đúp để đặt lại 0%",
                out _autoTuneFormantSlider, out _autoTuneFormantText);
            _autoTuneFormantSlider.MouseDoubleClick += (s, e) => _autoTuneFormantSlider.Value = 0;
            Grid.SetColumn(formantBlock, 0);
            row2.Children.Add(formantBlock);

            var retuneBlock = BuildAutoTuneSliderBlock(
                "Tốc độ bắt nốt (Retune)", 0, 100, 15, false,
                "0 ms = bắt nốt tức thì kiểu Rap/Robot; 30-80 ms = mượt mà tự nhiên",
                out _autoTuneRetuneSlider, out _autoTuneRetuneText);
            Grid.SetColumn(retuneBlock, 2);
            row2.Children.Add(retuneBlock);
            body.Children.Add(row2);

            var row3 = new Grid();
            row3.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row3.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            row3.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row3.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            row3.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var amountBlock = BuildAutoTuneSliderBlock(
                "Độ mạnh (Amount)", 0, 100, 95, false,
                "Mức độ kéo giọng về đúng cao độ âm giai (giảm còn 10-25% khi nói chuyện giọng nữ tự nhiên, tăng 80-100% khi hát)",
                out _autoTuneAmountSlider, out _autoTuneAmountText);
            Grid.SetColumn(amountBlock, 0);
            row3.Children.Add(amountBlock);

            var humanizeBlock = BuildAutoTuneSliderBlock(
                "Giữ rung (Humanize)", 0, 100, 20, false,
                "Giữ lại độ rung tự nhiên khi nói hoặc ngân dài, tránh giọng bị cứng máy móc",
                out _autoTuneHumanizeSlider, out _autoTuneHumanizeText);
            Grid.SetColumn(humanizeBlock, 2);
            row3.Children.Add(humanizeBlock);

            var mixBlock = BuildAutoTuneSliderBlock(
                "Hòa trộn (Mix)", 0, 100, 100, false,
                "Tỉ lệ trộn giữa giọng gốc và giọng đã xử lý (100% = hoàn toàn giọng sau chỉnh)",
                out _autoTuneMixSlider, out _autoTuneMixText);
            Grid.SetColumn(mixBlock, 4);
            row3.Children.Add(mixBlock);
            body.Children.Add(row3);

            root.Children.Add(body);
            root.Children.Add(BuildMonitorStrip());
            card.Child = root;
            return card;
        }

        private Border BuildMonitorStrip()
        {
            var strip = new Border
            {
                BorderBrush = BrushRes("Hairline"),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(0, 10, 0, 0),
                Margin = new Thickness(0, 10, 0, 0)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _monitorToggle = new ToggleButton
            {
                Content = "Nghe thử giọng",
                Style = StyleRes("MonitorPowerToggle"),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Phát lại trực tiếp giọng đã xử lý (Auto-Tune + lọc ồn) ra tai nghe/loa để nghe kết quả thực. Nên dùng tai nghe để tránh hú vọng."
            };
            _monitorToggle.Checked += OnMonitorToggleChanged;
            _monitorToggle.Unchecked += OnMonitorToggleChanged;
            Grid.SetColumn(_monitorToggle, 0);
            grid.Children.Add(_monitorToggle);

            _monitorDeviceCombo = new ComboBox
            {
                Style = StyleRes("GraphiteComboBox"),
                Height = 28,
                ItemTemplate = BuildDeviceComboTemplate(),
                ToolTip = "Chọn tai nghe hoặc loa thật để nghe thử giọng trực tiếp"
            };
            _monitorDeviceCombo.SelectionChanged += OnMonitorDeviceSelectionChanged;
            Grid.SetColumn(_monitorDeviceCombo, 2);
            grid.Children.Add(_monitorDeviceCombo);

            var volPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Âm lượng phát lại ra tai nghe (không ảnh hưởng âm lượng gửi đi Discord/Zalo)"
            };
            volPanel.Children.Add(new TextBlock
            {
                Text = "Loa thử",
                FontSize = 11.5,
                Foreground = BrushRes("TextMuted"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });
            _monitorVolSlider = new Slider
            {
                Style = StyleRes("MiniFader"),
                Width = 88,
                Minimum = 0,
                Maximum = 150,
                Value = 100,
                VerticalAlignment = VerticalAlignment.Center
            };
            _monitorVolSlider.ValueChanged += (s, e) =>
            {
                int val = (int)Math.Round(_monitorVolSlider.Value);
                _monitorVolText.Text = val + "%";
                _engine.MonitorVolume = val / 100f;
                _settings.MonitorVolumePercent = val;
            };
            volPanel.Children.Add(_monitorVolSlider);
            _monitorVolText = new TextBlock
            {
                Text = "100%",
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11.5,
                Foreground = BrushRes("TextSecondary"),
                Width = 36,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            };
            volPanel.Children.Add(_monitorVolText);
            Grid.SetColumn(volPanel, 4);
            grid.Children.Add(volPanel);

            strip.Child = grid;
            return strip;
        }

        private UIElement BuildAutoTuneSliderBlock(string label, double min, double max, double initial, bool bipolar, string tooltip, out Slider slider, out TextBlock valueText)
        {
            var panel = new StackPanel { ToolTip = tooltip };
            var top = new Grid { Margin = new Thickness(0, 0, 0, 2) };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            top.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 11.5,
                Foreground = BrushRes("TextMuted"),
                VerticalAlignment = VerticalAlignment.Center
            });

            valueText = new TextBlock
            {
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11.5,
                Foreground = BrushRes("TextSecondary"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(valueText, 1);
            top.Children.Add(valueText);
            panel.Children.Add(top);

            slider = new Slider
            {
                Style = StyleRes(bipolar ? "BipolarFader" : "MiniFader"),
                Minimum = min,
                Maximum = max,
                Value = initial
            };
            slider.ValueChanged += (s, e) => { if (!_suppressAutoTuneEvents) SyncAutoTuneToEngineAndLabels(); };
            panel.Children.Add(slider);
            return panel;
        }

        private void AddAutoTunePresetButton(WrapPanel bar, string title, int retuneMs, int amount, int humanize, int transpose, int formant, int mix)
        {
            var btn = new Button
            {
                Content = title,
                Style = StyleRes("PresetPillButton"),
                Margin = new Thickness(0, 0, 6, 0),
                Tag = new[] { retuneMs, amount, humanize, transpose, formant, mix }
            };
            btn.Click += (s, e) =>
            {
                _suppressAutoTuneEvents = true;
                try
                {
                    _autoTuneToggle.IsChecked = true;
                    _autoTuneRetuneSlider.Value = retuneMs;
                    _autoTuneAmountSlider.Value = amount;
                    _autoTuneHumanizeSlider.Value = humanize;
                    _autoTuneTransposeSlider.Value = transpose;
                    _autoTuneFormantSlider.Value = formant;
                    _autoTuneMixSlider.Value = mix;
                }
                finally
                {
                    _suppressAutoTuneEvents = false;
                }
                SyncAutoTuneToEngineAndLabels();
            };
            _autoTunePresetBtns.Add(btn);
            bar.Children.Add(btn);
        }

        private void UpdatePresetHighlights(int retune, int amount, int humanize, int transpose, int formant, int mix)
        {
            for (int i = 0; i < _autoTunePresetBtns.Count; i++)
            {
                var btn = _autoTunePresetBtns[i];
                var p = btn.Tag as int[];
                bool match = p != null && p[0] == retune && p[1] == amount && p[2] == humanize && p[3] == transpose && p[4] == formant && p[5] == mix;
                if (match)
                {
                    btn.Background = new SolidColorBrush(Color.FromRgb(38, 46, 42));
                    btn.BorderBrush = BrushRes("SignalGreen");
                    btn.Foreground = BrushRes("TextPrimary");
                }
                else
                {
                    btn.ClearValue(Button.BackgroundProperty);
                    btn.ClearValue(Button.BorderBrushProperty);
                    btn.ClearValue(Button.ForegroundProperty);
                }
            }
        }

        private Border BuildRoutingCard()
        {
            var card = new Border
            {
                Background = BrushRes("BgCard"),
                BorderBrush = BrushRes("Hairline"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(18, 12, 18, 12),
                Margin = new Thickness(0, 10, 0, 0)
            };

            var stack = new StackPanel();
            var devTpl = BuildDeviceComboTemplate();

            var head = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            head.Children.Add(new TextBlock
            {
                Text = "Định tuyến",
                FontSize = 13,
                FontWeight = FontWeights.Medium,
                Foreground = BrushRes("TextSecondary"),
                VerticalAlignment = VerticalAlignment.Center
            });

            var rescanBtn = new Button
            {
                Style = StyleRes("IconButton"),
                Width = 24,
                Height = 24,
                ToolTip = "Quét lại thiết bị âm thanh",
                Content = CreateLineIcon("M 13.5,8 A 5.5,5.5 0 1 1 11.9,4.1 M 13.5,2.5 L 13.5,5.5 L 10.5,5.5", 14)
            };
            rescanBtn.Click += (s, e) => RefreshAudioDevices(preserveSelection: true);
            Grid.SetColumn(rescanBtn, 1);
            head.Children.Add(rescanBtn);
            stack.Children.Add(head);

            var patch = new Grid();
            patch.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            patch.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            patch.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var leftCol = new StackPanel();
            leftCol.Children.Add(new TextBlock
            {
                Text = "Micro đầu vào",
                FontSize = 12,
                Foreground = BrushRes("TextMuted"),
                Margin = new Thickness(0, 0, 0, 4)
            });
            _realMicCombo = new ComboBox { Style = StyleRes("GraphiteComboBox"), ItemTemplate = devTpl };
            _realMicCombo.SelectionChanged += OnDeviceSelectionChanged;
            leftCol.Children.Add(_realMicCombo);
            Grid.SetColumn(leftCol, 0);
            patch.Children.Add(leftCol);

            var arrow = CreateLineIcon("M 3,8 L 13,8 M 9,4 L 13,8 L 9,12", 14);
            arrow.Margin = new Thickness(0, 20, 0, 0);
            arrow.HorizontalAlignment = HorizontalAlignment.Center;
            arrow.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(arrow, 1);
            patch.Children.Add(arrow);

            var rightCol = new StackPanel();
            rightCol.Children.Add(new TextBlock
            {
                Text = "Đầu ra mic ảo",
                FontSize = 12,
                Foreground = BrushRes("TextMuted"),
                Margin = new Thickness(0, 0, 0, 4)
            });
            _virtualMicCombo = new ComboBox { Style = StyleRes("GraphiteComboBox"), ItemTemplate = devTpl };
            _virtualMicCombo.SelectionChanged += OnDeviceSelectionChanged;
            rightCol.Children.Add(_virtualMicCombo);
            Grid.SetColumn(rightCol, 2);
            patch.Children.Add(rightCol);

            stack.Children.Add(patch);

            var hintRow = new Grid { Margin = new Thickness(0, 12, 0, 0) };
            hintRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            hintRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hintRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _routeDot = new Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = BrushRes("SignalGreen"),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_routeDot, 0);
            hintRow.Children.Add(_routeDot);

            _routeHintText = new TextBlock
            {
                FontSize = 12,
                Foreground = BrushRes("TextSecondary"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_routeHintText, 1);
            hintRow.Children.Add(_routeHintText);

            var hintActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            _copyMicNameBtn = new Button
            {
                Content = "Sao chép tên",
                Style = StyleRes("TextActionButton"),
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(8, 0, 0, 0)
            };
            _copyMicNameBtn.Click += OnCopyCallMicNameClick;
            hintActions.Children.Add(_copyMicNameBtn);

            _downloadVbCableBtn = new Button
            {
                Content = "Tải VB-Cable",
                Style = StyleRes("SecondaryButton"),
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(8, 0, 0, 0),
                Visibility = Visibility.Collapsed
            };
            _downloadVbCableBtn.Click += (s, e) =>
            {
                try { Process.Start(new ProcessStartInfo("https://vb-audio.com/Cable/") { UseShellExecute = true }); }
                catch { }
            };
            hintActions.Children.Add(_downloadVbCableBtn);

            Grid.SetColumn(hintActions, 2);
            hintRow.Children.Add(hintActions);

            stack.Children.Add(hintRow);
            card.Child = stack;
            return card;
        }

        private UIElement BuildTransportBar()
        {
            var bar = new Grid { Height = 36, Margin = new Thickness(0, 12, 0, 0) };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _transportPatchText = new TextBlock
            {
                Text = "Chọn ứng dụng bên trái rồi bắt đầu phát",
                FontSize = 12,
                Foreground = BrushRes("TextMuted"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(2, 0, 16, 0)
            };
            Grid.SetColumn(_transportPatchText, 0);
            bar.Children.Add(_transportPatchText);

            _startStopBtn = new Button
            {
                Content = "Bắt đầu phát",
                Style = StyleRes("PrimaryTransportButton")
            };
            _startStopBtn.Click += OnStartStopClick;
            Grid.SetColumn(_startStopBtn, 1);
            bar.Children.Add(_startStopBtn);

            return bar;
        }

        private System.Windows.Shapes.Path CreateLineIcon(string pathData, double size)
        {
            return new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(pathData),
                Stroke = BrushRes("TextMuted"),
                StrokeThickness = 1.5,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform
            };
        }

        private void OnCopyCallMicNameClick(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_currentCallMicName)) return;
            try
            {
                Clipboard.SetText(_currentCallMicName);
                _copyMicNameBtn.Content = "Đã chép";
                if (_copyResetTimer == null)
                {
                    _copyResetTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
                    _copyResetTimer.Tick += (s2, e2) =>
                    {
                        _copyResetTimer.Stop();
                        _copyMicNameBtn.Content = "Sao chép tên";
                    };
                }
                _copyResetTimer.Stop();
                _copyResetTimer.Start();
            }
            catch { }
        }

        private void RefreshAudioDevices(bool preserveSelection)
        {
            string prevRealId = preserveSelection ? (_realMicCombo.SelectedItem as AudioEndpointInfo)?.Id : _settings.LastRealMicId;
            string prevVirtId = preserveSelection ? (_virtualMicCombo.SelectedItem as AudioEndpointInfo)?.Id : _settings.LastVirtualMicId;
            string prevMonitorId = preserveSelection ? (_monitorDeviceCombo?.SelectedItem as AudioEndpointInfo)?.Id : _settings.LastMonitorDeviceId;

            AudioDeviceManager.EnumerateDevices(out _renderDevices, out _captureDevices);
            _monitorDevices = _renderDevices
                .OrderBy(d => d.IsVirtualCable)
                .ThenByDescending(d => d.IsDefault && !d.IsVirtualCable)
                .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            _suppressSelectionEvents = true;
            try
            {
                _virtualMicCombo.ItemsSource = _renderDevices;
                _realMicCombo.ItemsSource = _captureDevices;
                _monitorDeviceCombo.ItemsSource = _monitorDevices;

                AudioEndpointInfo chosenVirt = null;
                if (!string.IsNullOrEmpty(prevVirtId))
                    chosenVirt = _renderDevices.FirstOrDefault(d => d.Id == prevVirtId);
                if (chosenVirt == null)
                    chosenVirt = _renderDevices.FirstOrDefault(d => d.IsVirtualCable) ?? _renderDevices.FirstOrDefault();
                _virtualMicCombo.SelectedItem = chosenVirt;

                AudioEndpointInfo chosenReal = null;
                if (!string.IsNullOrEmpty(prevRealId))
                    chosenReal = _captureDevices.FirstOrDefault(d => d.Id == prevRealId);
                if (chosenReal == null || (chosenVirt != null && chosenReal.Id == chosenVirt.PairedCaptureId))
                {
                    chosenReal = _captureDevices.FirstOrDefault(d => !d.IsVirtualCable && (chosenVirt == null || d.Id != chosenVirt.PairedCaptureId))
                                 ?? _captureDevices.FirstOrDefault();
                }
                _realMicCombo.SelectedItem = chosenReal;

                AudioEndpointInfo chosenMonitor = null;
                if (!string.IsNullOrEmpty(prevMonitorId))
                    chosenMonitor = _monitorDevices.FirstOrDefault(d => d.Id == prevMonitorId);
                if (chosenMonitor == null || (chosenVirt != null && chosenMonitor.Id == chosenVirt.Id))
                {
                    chosenMonitor = _monitorDevices.FirstOrDefault(d => !d.IsVirtualCable && d.IsDefault && (chosenVirt == null || d.Id != chosenVirt.Id))
                                    ?? _monitorDevices.FirstOrDefault(d => !d.IsVirtualCable && (chosenVirt == null || d.Id != chosenVirt.Id))
                                    ?? _monitorDevices.FirstOrDefault();
                }
                _monitorDeviceCombo.SelectedItem = chosenMonitor;
            }
            finally
            {
                _suppressSelectionEvents = false;
            }

            UpdateRoutingHint();
            UpdateTransportPatchSummary();
        }

        private void OnDeviceSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressSelectionEvents) return;
            var realMic = _realMicCombo.SelectedItem as AudioEndpointInfo;
            var virtMic = _virtualMicCombo.SelectedItem as AudioEndpointInfo;
            if (realMic != null) _settings.LastRealMicId = realMic.Id;
            if (virtMic != null) _settings.LastVirtualMicId = virtMic.Id;
            UpdateRoutingHint();
            UpdateTransportPatchSummary();

            if (_engine.IsRunning && !HasFeedbackConflict())
            {
                bool keepMonitor = _monitorToggle != null && _monitorToggle.IsChecked == true;
                StopMixer();
                if (keepMonitor) SetMonitorToggleCheckedSilently(true);
                StartMixer();
            }
            else if (_engine.IsMonitorPreview && realMic != null)
            {
                RestartMonitorPreviewIfActive();
            }
        }

        private void OnMonitorDeviceSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressSelectionEvents) return;
            var monDev = _monitorDeviceCombo.SelectedItem as AudioEndpointInfo;
            if (monDev != null) _settings.LastMonitorDeviceId = monDev.Id;

            if (_monitorToggle != null && _monitorToggle.IsChecked == true)
            {
                if (_engine.IsRunning)
                {
                    _engine.SetBroadcastMonitor(monDev != null, monDev?.Id);
                    UpdateRunningVisualState(true);
                }
                else if (_engine.IsMonitorPreview)
                {
                    RestartMonitorPreviewIfActive();
                }
            }
        }

        private void SetMonitorToggleCheckedSilently(bool isChecked)
        {
            if (_monitorToggle == null) return;
            _suppressMonitorToggleEvents = true;
            try
            {
                _monitorToggle.IsChecked = isChecked;
                _monitorToggle.Content = isChecked ? "Đang nghe thử" : "Nghe thử giọng";
            }
            finally
            {
                _suppressMonitorToggleEvents = false;
            }
            if (_trayToggleMonitorItem != null)
                _trayToggleMonitorItem.Text = isChecked ? "Tắt nghe thử giọng" : "Bật nghe thử giọng";
        }

        private void OnMonitorToggleChanged(object sender, RoutedEventArgs e)
        {
            if (_suppressMonitorToggleEvents) return;
            bool wantOn = _monitorToggle.IsChecked == true;
            if (!wantOn)
            {
                _engine.StopMonitor();
                SetMonitorToggleCheckedSilently(false);
                UpdateRunningVisualState(_engine.IsRunning);
                return;
            }

            var realMic = _realMicCombo.SelectedItem as AudioEndpointInfo;
            var monDev = _monitorDeviceCombo.SelectedItem as AudioEndpointInfo;
            var virtDev = _virtualMicCombo.SelectedItem as AudioEndpointInfo;

            if (realMic == null)
            {
                SetMonitorToggleCheckedSilently(false);
                MessageBox.Show(this, "Vui lòng chọn Micro đầu vào trước khi nghe thử giọng.", "Thiếu micro", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (monDev == null)
            {
                SetMonitorToggleCheckedSilently(false);
                MessageBox.Show(this, "Vui lòng chọn tai nghe hoặc loa thật để nghe thử giọng.", "Thiếu loa nghe thử", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (virtDev != null && monDev.Id == virtDev.Id)
            {
                SetMonitorToggleCheckedSilently(false);
                MessageBox.Show(this, "Thiết bị nghe thử đang trùng với Đầu ra mic ảo. Hãy chọn tai nghe hoặc loa thật của bạn để nghe thử.", "Trùng thiết bị đầu ra", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!string.IsNullOrEmpty(monDev.PairedCaptureId) && monDev.PairedCaptureId == realMic.Id)
            {
                SetMonitorToggleCheckedSilently(false);
                MessageBox.Show(this, "Thiết bị nghe thử và Micro đầu vào đang tạo vòng lặp mic ảo. Hãy chọn tai nghe hoặc loa thật.", "Tránh hú vọng", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                if (_engine.IsRunning)
                    _engine.SetBroadcastMonitor(true, monDev.Id);
                else
                    _engine.StartMonitorPreview(realMic.Id, monDev.Id);

                SetMonitorToggleCheckedSilently(true);
                UpdateRunningVisualState(_engine.IsRunning);
            }
            catch (Exception ex)
            {
                _engine.StopMonitor();
                SetMonitorToggleCheckedSilently(false);
                UpdateRunningVisualState(_engine.IsRunning);
                MessageBox.Show(this, "Không thể bật nghe thử giọng:\n\n" + ex.Message, "Lỗi nghe thử", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void RestartMonitorPreviewIfActive()
        {
            if (!_engine.IsMonitorPreview) return;
            var realMic = _realMicCombo.SelectedItem as AudioEndpointInfo;
            var monDev = _monitorDeviceCombo.SelectedItem as AudioEndpointInfo;
            if (realMic == null || monDev == null)
            {
                _engine.StopMonitor();
                SetMonitorToggleCheckedSilently(false);
                UpdateRunningVisualState(false);
                return;
            }
            try
            {
                _engine.StartMonitorPreview(realMic.Id, monDev.Id);
                SetMonitorToggleCheckedSilently(true);
                UpdateRunningVisualState(false);
            }
            catch
            {
                _engine.StopMonitor();
                SetMonitorToggleCheckedSilently(false);
                UpdateRunningVisualState(false);
            }
        }

        private bool HasFeedbackConflict()
        {
            var realMic = _realMicCombo.SelectedItem as AudioEndpointInfo;
            var virtMic = _virtualMicCombo.SelectedItem as AudioEndpointInfo;
            if (realMic == null || virtMic == null) return false;
            if (!string.IsNullOrEmpty(virtMic.PairedCaptureId) && realMic.Id == virtMic.PairedCaptureId)
                return true;
            if (virtMic.IsVirtualCable && realMic.IsVirtualCable &&
                string.Equals(realMic.Name, virtMic.Name, StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        private void UpdateRoutingHint()
        {
            var virtMic = _virtualMicCombo.SelectedItem as AudioEndpointInfo;
            _routeHintText.Inlines.Clear();
            _copyMicNameBtn.Visibility = Visibility.Collapsed;
            _downloadVbCableBtn.Visibility = Visibility.Collapsed;
            _currentCallMicName = null;

            if (HasFeedbackConflict())
            {
                _routeDot.Fill = BrushRes("SignalRed");
                _routeHintText.Inlines.Add(new Run("Trùng mic ảo ở cả đầu vào và đầu ra — hãy đổi Micro đầu vào sang mic thật để tránh hú vọng")
                {
                    Foreground = BrushRes("SignalRed")
                });
                return;
            }

            if (virtMic == null)
            {
                _routeDot.Fill = BrushRes("SignalAmber");
                _routeHintText.Inlines.Add(new Run("Chưa tìm thấy thiết bị âm thanh đầu ra") { Foreground = BrushRes("SignalAmber") });
                return;
            }

            if (virtMic.IsVirtualCable)
            {
                string callMic = !string.IsNullOrEmpty(virtMic.PairedCaptureName) ? virtMic.PairedCaptureName : virtMic.Name;
                string shortCallMic = ShortDeviceName(callMic);
                _currentCallMicName = callMic;
                string activeConflict = AudioDeviceManager.CheckActiveConflictOnRenderDevice(virtMic.Id);

                if (!string.IsNullOrEmpty(activeConflict))
                {
                    _routeDot.Fill = BrushRes("SignalAmber");
                    _routeHintText.Inlines.Add(new Run("Micro trong app gọi: ") { Foreground = BrushRes("TextMuted") });
                    _routeHintText.Inlines.Add(new Run(shortCallMic) { Foreground = BrushRes("TextPrimary"), FontWeight = FontWeights.Medium });
                    _routeHintText.Inlines.Add(new Run("  ·  đang dùng chung với " + activeConflict) { Foreground = BrushRes("SignalAmber") });
                }
                else
                {
                    _routeDot.Fill = BrushRes("SignalGreen");
                    _routeHintText.Inlines.Add(new Run("Micro trong Discord, Zalo, Meet: ") { Foreground = BrushRes("TextMuted") });
                    _routeHintText.Inlines.Add(new Run(shortCallMic) { Foreground = BrushRes("TextPrimary"), FontWeight = FontWeights.Medium });
                }
                _routeHintText.ToolTip = callMic;
                _copyMicNameBtn.Visibility = Visibility.Visible;
            }
            else
            {
                bool hasAnyVirtual = _renderDevices.Any(d => d.IsVirtualCable);
                _routeDot.Fill = BrushRes("SignalAmber");
                if (hasAnyVirtual)
                {
                    _routeHintText.Inlines.Add(new Run("Thiết bị này là loa thường — hãy chọn thiết bị có ghi (Mic ảo) ở ô bên phải")
                    {
                        Foreground = BrushRes("SignalAmber")
                    });
                }
                else
                {
                    _routeHintText.Inlines.Add(new Run("Máy chưa có mic ảo — cài VB-Cable miễn phí để phát vào micro")
                    {
                        Foreground = BrushRes("SignalAmber")
                    });
                    _downloadVbCableBtn.Visibility = Visibility.Visible;
                }
            }
        }

        private void RefreshApplications()
        {
            var prevSelected = new HashSet<uint>(_allApps.Where(a => a.IsSelected).Select(a => a.RootPid));
            _allApps = AudioDeviceManager.GetApplications(prevSelected);
            ApplyAppFilter();
            UpdateSelectionAndEngine();
        }

        private void ApplyAppFilter()
        {
            string q = (_searchBox?.Text ?? "").Trim();
            _filteredApps.Clear();
            foreach (var app in _allApps)
            {
                if (string.IsNullOrEmpty(q) ||
                    (app.PrimaryTitle != null && app.PrimaryTitle.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (app.ProcessName != null && app.ProcessName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (app.FriendlyProcessName != null && app.FriendlyProcessName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    _filteredApps.Add(app);
                }
            }
        }

        private void OnCaptureModeChanged(object sender, RoutedEventArgs e)
        {
            if (_appPickerPanel == null || _systemModePanel == null) return;
            bool sysMode = _modeSystemRadio.IsChecked == true;
            _appPickerPanel.Visibility = sysMode ? Visibility.Collapsed : Visibility.Visible;
            _systemModePanel.Visibility = sysMode ? Visibility.Visible : Visibility.Collapsed;
            UpdateSelectionAndEngine();
        }

        private void UpdateSelectionAndEngine()
        {
            bool sysMode = _modeSystemRadio.IsChecked == true;
            var selected = _allApps.Where(a => a.IsSelected).ToList();

            if (_engine.IsRunning)
            {
                _engine.UpdateTargetApps(sysMode, selected.Select(a => a.RootPid));
            }
            UpdateTransportPatchSummary();
        }

        private void UpdateTransportPatchSummary()
        {
            bool sysMode = _modeSystemRadio != null && _modeSystemRadio.IsChecked == true;
            var selectedNames = _allApps.Where(a => a.IsSelected).Select(a => a.FriendlyProcessName).ToList();
            string src = sysMode
                ? "Toàn máy"
                : (selectedNames.Count > 0 ? string.Join(", ", selectedNames) : null);

            string mic = ShortDeviceName((_realMicCombo?.SelectedItem as AudioEndpointInfo)?.Name);
            string dst = ShortDeviceName((_virtualMicCombo?.SelectedItem as AudioEndpointInfo)?.PairedCaptureName
                                         ?? (_virtualMicCombo?.SelectedItem as AudioEndpointInfo)?.Name);

            string atTag = _engine.AutoTuneEnabled ? " + Auto-Tune" : "";
            if (_engine.IsMonitorPreview && !_engine.IsRunning)
            {
                string monName = ShortDeviceName((_monitorDeviceCombo?.SelectedItem as AudioEndpointInfo)?.Name);
                _transportPatchText.Text = "Đang nghe thử thực: " + mic + atTag + "  →  " + monName + " (chưa phát vào mic ảo)";
                _transportPatchText.Foreground = BrushRes("SignalAmber");
                return;
            }

            if (src == null)
            {
                if (_engine.IsRunning)
                {
                    _transportPatchText.Text = "Đang phát micro" + atTag + " (" + mic + " → " + dst + ")";
                    _transportPatchText.Foreground = BrushRes("TextSecondary");
                }
                else if (_engine.AutoTuneEnabled)
                {
                    _transportPatchText.Text = mic + " + Auto-Tune  →  " + dst + "  (có thể chọn thêm ứng dụng bên trái)";
                    _transportPatchText.Foreground = BrushRes("TextMuted");
                }
                else
                {
                    _transportPatchText.Text = "Chọn một ứng dụng bên trái rồi bắt đầu phát";
                    _transportPatchText.Foreground = BrushRes("TextMuted");
                }
            }
            else
            {
                _transportPatchText.Text = src + " + " + mic + atTag + "  →  " + dst;
                _transportPatchText.Foreground = _engine.IsRunning ? BrushRes("TextSecondary") : BrushRes("TextMuted");
            }
        }

        private static string ShortDeviceName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "Chưa chọn";
            int idx = name.IndexOf(" (", StringComparison.Ordinal);
            string s = idx > 6 ? name.Substring(0, idx) : name;
            return s.Length > 34 ? s.Substring(0, 33) + "…" : s;
        }

        private void OnStartStopClick(object sender, RoutedEventArgs e)
        {
            if (_engine.IsRunning) StopMixer();
            else StartMixer();
        }

        private void StartMixer()
        {
            if (HasFeedbackConflict())
            {
                MessageBox.Show(this,
                    "Micro đầu vào đang trùng với thiết bị Mic ảo đầu ra. Hãy đổi Micro đầu vào sang tai nghe hoặc micro thật để tránh hú vọng.",
                    "Tránh vòng lặp âm thanh", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var virtMic = _virtualMicCombo.SelectedItem as AudioEndpointInfo;
            var realMic = _realMicCombo.SelectedItem as AudioEndpointInfo;
            if (virtMic == null)
            {
                MessageBox.Show(this, "Vui lòng chọn thiết bị Đầu ra mic ảo.", "Thiếu thiết bị", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            bool sysMode = _modeSystemRadio.IsChecked == true;
            var selectedPids = _allApps.Where(a => a.IsSelected).Select(a => a.RootPid).ToList();
            if (!sysMode && selectedPids.Count == 0 && !_engine.AutoTuneEnabled)
            {
                MessageBox.Show(this,
                    "Hãy chọn ít nhất một ứng dụng ở cột bên trái (ví dụ Google Chrome), chuyển sang chế độ Toàn máy, hoặc bật Auto-Tune để phát riêng micro.",
                    "Chưa chọn nguồn âm", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (!virtMic.IsVirtualCable)
            {
                var confirm = MessageBox.Show(this,
                    "Thiết bị \"" + virtMic.Name + "\" không phải mic ảo. Bạn có chắc muốn phát ra thiết bị này không?",
                    "Xác nhận thiết bị đầu ra", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (confirm != MessageBoxResult.Yes) return;
            }

            try
            {
                bool enableMonitor = _monitorToggle != null && _monitorToggle.IsChecked == true;
                var monDev = _monitorDeviceCombo?.SelectedItem as AudioEndpointInfo;
                if (enableMonitor && (monDev == null || monDev.Id == virtMic.Id))
                {
                    enableMonitor = false;
                    SetMonitorToggleCheckedSilently(false);
                }

                _engine.Start(new MixerConfig
                {
                    VirtualMicRenderDeviceId = virtMic.Id,
                    RealMicCaptureDeviceId = realMic?.Id,
                    CaptureAllSystemAudio = sysMode,
                    TargetAppPids = selectedPids
                }, enableMonitor, monDev?.Id);
                UpdateRunningVisualState(true);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Không thể bắt đầu phát:\n\n" + ex.Message, "Lỗi âm thanh", MessageBoxButton.OK, MessageBoxImage.Error);
                UpdateRunningVisualState(false);
            }
        }

        private void StopMixer()
        {
            _engine.Stop();
            SetMonitorToggleCheckedSilently(false);
            UpdateRunningVisualState(false);
        }

        private void UpdateRunningVisualState(bool running)
        {
            bool previewing = !running && _engine.IsMonitorPreview;
            bool monActive = _engine.IsMonitorActive;
            if (running)
            {
                _startStopBtn.Content = "Dừng phát";
                _startStopBtn.Background = new SolidColorBrush(Color.FromRgb(210, 48, 52));
                _startStopBtn.Foreground = new SolidColorBrush(Color.FromRgb(250, 250, 250));
                _liveDot.Fill = BrushRes("SignalGreen");
                _liveStatusText.Foreground = BrushRes("SignalGreen");
                _liveStatusText.Text = (_engine.SampleRate / 1000.0).ToString("0.0") + " kHz" + (monActive ? " · Nghe thử" : "");
                if (_trayToggleRunItem != null) _trayToggleRunItem.Text = "Dừng phát";
            }
            else if (previewing)
            {
                _startStopBtn.Content = "Bắt đầu phát";
                _startStopBtn.Background = new SolidColorBrush(Color.FromRgb(237, 237, 237));
                _startStopBtn.Foreground = new SolidColorBrush(Color.FromRgb(20, 20, 21));
                _liveDot.Fill = BrushRes("SignalAmber");
                _liveStatusText.Foreground = BrushRes("SignalAmber");
                _liveStatusText.Text = "Nghe thử · " + (_engine.SampleRate / 1000.0).ToString("0.0") + " kHz";
                if (_trayToggleRunItem != null) _trayToggleRunItem.Text = "Bắt đầu phát";

                _appMeter.Reset();
                _duckText.Visibility = Visibility.Collapsed;
            }
            else
            {
                _startStopBtn.Content = "Bắt đầu phát";
                _startStopBtn.Background = new SolidColorBrush(Color.FromRgb(237, 237, 237));
                _startStopBtn.Foreground = new SolidColorBrush(Color.FromRgb(20, 20, 21));
                _liveDot.Fill = BrushRes("TextMuted");
                _liveStatusText.Foreground = BrushRes("TextMuted");
                _liveStatusText.Text = "Đang nghỉ";
                if (_trayToggleRunItem != null) _trayToggleRunItem.Text = "Bắt đầu phát";

                _appMeter.Reset();
                _micMeter.Reset();
                _masterMeter.Reset();
                _masterPeakText.Text = "-∞ dB";
                _duckText.Visibility = Visibility.Collapsed;
                _clipText.Visibility = Visibility.Collapsed;
                _autoTuneNoteText.Text = "-- → --";
                _autoTuneNoteText.Foreground = BrushRes("TextMuted");
                _autoTunePitchMeter.Reset();
            }
            UpdateTransportPatchSummary();
        }

        private void OnToggleAppMute(object sender, RoutedEventArgs e)
        {
            _engine.AppMuted = !_engine.AppMuted;
            UpdateMutePads();
        }

        private void OnToggleMicMute(object sender, RoutedEventArgs e)
        {
            _engine.MicMuted = !_engine.MicMuted;
            UpdateMutePads();
        }

        private void UpdateMutePads()
        {
            ApplyMutePadStyle(_appMutePad, _engine.AppMuted);
            ApplyMutePadStyle(_micMutePad, _engine.MicMuted);
            if (_trayToggleAppMuteItem != null)
                _trayToggleAppMuteItem.Text = _engine.AppMuted ? "Bật tiếng nhạc ứng dụng" : "Tắt tiếng nhạc ứng dụng";
            if (_trayToggleMicMuteItem != null)
                _trayToggleMicMuteItem.Text = _engine.MicMuted ? "Bật tiếng micro" : "Tắt tiếng micro";
        }

        private void ApplyMutePadStyle(Button pad, bool muted)
        {
            if (muted)
            {
                pad.Background = new SolidColorBrush(Color.FromRgb(145, 32, 36));
                pad.BorderBrush = new SolidColorBrush(Color.FromRgb(229, 72, 77));
                pad.Foreground = new SolidColorBrush(Color.FromRgb(255, 235, 235));
            }
            else
            {
                pad.ClearValue(Button.BackgroundProperty);
                pad.ClearValue(Button.BorderBrushProperty);
                pad.ClearValue(Button.ForegroundProperty);
            }
        }

        private void OnMeterTick(object sender, EventArgs e)
        {
            if (!_engine.IsRunning && !_engine.IsMonitorPreview) return;
            var st = _engine.GetStatus();
            _appMeter.SetLevel(st.AppMeter);
            _micMeter.SetLevel(st.MicMeter);
            _masterMeter.SetStereoLevels(st.OutputMeterL, st.OutputMeterR);

            double peakDb = SegmentedMeter.LinearToDb(st.OutputMeter);
            _masterPeakText.Text = peakDb <= -54.0 ? "-∞ dB" : string.Format("{0:0.0} dB", peakDb);
            _duckText.Visibility = st.IsDuckingActive ? Visibility.Visible : Visibility.Collapsed;
            _clipText.Visibility = st.IsClipping ? Visibility.Visible : Visibility.Collapsed;

            if (st.AutoTuneEnabled && st.AutoTuneVoiced)
            {
                _autoTuneNoteText.Text = st.AutoTuneDetectedNote + " → " + st.AutoTuneTargetNote;
                _autoTuneNoteText.Foreground = BrushRes("SignalGreen");
                _autoTunePitchMeter.SetCorrection(st.AutoTuneCorrectionCents, true);
            }
            else
            {
                _autoTuneNoteText.Text = st.AutoTuneEnabled ? "Chờ giọng..." : "-- → --";
                _autoTuneNoteText.Foreground = BrushRes("TextMuted");
                _autoTunePitchMeter.SetCorrection(0f, false);
            }
        }

        private async void OnTestVirtualMicClick(object sender, RoutedEventArgs e)
        {
            if (_isTestingLoopback) return;
            var virtMic = _virtualMicCombo.SelectedItem as AudioEndpointInfo;
            if (virtMic == null) return;

            bool wasRunning = _engine.IsRunning;
            if (wasRunning || _engine.IsMonitorPreview) StopMixer();

            _isTestingLoopback = true;
            _testMicBtn.IsEnabled = false;
            _testMicBtn.Content = "Đang kiểm tra...";
            try
            {
                var result = await AudioDeviceManager.TestVirtualMicLoopbackAsync(virtMic.Id, virtMic.Name);
                MessageBox.Show(this, result.Message,
                    result.Success ? "Mic ảo hoạt động tốt" : "Không phát hiện nối vòng Mic ảo",
                    MessageBoxButton.OK,
                    result.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
            }
            finally
            {
                _isTestingLoopback = false;
                _testMicBtn.IsEnabled = true;
                _testMicBtn.Content = "Kiểm tra mic ảo";
                if (wasRunning) StartMixer();
            }
        }

        private void OnShowGuideClick(object sender, RoutedEventArgs e)
        {
            string micToPick = !string.IsNullOrEmpty(_currentCallMicName)
                ? _currentCallMicName
                : "SteelSeries Sonar - Microphone hoặc CABLE Output (VB-Audio Virtual Cable)";

            string guide =
                "Cách dùng nhanh (ví dụ phát nhạc YouTube hoặc chỉnh Auto-Tune / Giọng nữ khi đang đàm thoại):\n\n" +
                "1. Chọn ứng dụng phát nhạc (như Google Chrome) ở cột Nguồn âm thanh bên trái — hoặc bật Auto-Tune để xử lý giọng trực tiếp.\n\n" +
                "2. Ở mục Auto-Tune, chọn chế độ nhanh (Tự nhiên / Pop / Rap / Giọng nữ / Nữ ngọt / Giọng trầm), chỉnh Tông, Âm giai, Dịch tông, Âm sắc (Formant) và bật Nghe thử giọng để nghe trực tiếp qua tai nghe.\n\n" +
                "3. Ở mục Định tuyến, kiểm tra Micro đầu vào là tai nghe/mic thật và Đầu ra mic ảo là cáp mic ảo.\n\n" +
                "4. Bấm Bắt đầu phát, rồi trong Discord / Zalo / Messenger / Zoom / Google Meet chọn Micro là:\n" +
                "   " + micToPick + "\n\n" +
                "Mẹo chống vọng: Nếu gọi điện trên trình duyệt web (Meet, Messenger Web), hãy mở YouTube ở một trình duyệt khác để không thu nhầm giọng người đối thoại.";

            MessageBox.Show(this, guide, "Hướng dẫn MicMixer", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void OnEngineError(string msg)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_engine.IsMonitorActive)
                    SetMonitorToggleCheckedSilently(false);
                if (!_engine.IsRunning && !_engine.IsMonitorPreview)
                    UpdateRunningVisualState(false);
                _transportPatchText.Text = msg;
                _transportPatchText.Foreground = BrushRes("SignalRed");
            }));
        }

        private void OnTargetAppExited(uint exitedPid)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                var item = _allApps.FirstOrDefault(a => a.RootPid == exitedPid);
                if (item != null) item.IsSelected = false;
                RefreshApplications();
            }));
        }

        private void SetupTrayIcon()
        {
            try
            {
                System.Drawing.Icon drawingIcon = null;
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("MicMixer.app.ico"))
                {
                    if (s != null) drawingIcon = new System.Drawing.Icon(s);
                }

                var menu = new WinForms.ContextMenuStrip();
                var openItem = new WinForms.ToolStripMenuItem("Mở MicMixer");
                openItem.Click += (s, e) => RestoreFromTray();

                _trayToggleRunItem = new WinForms.ToolStripMenuItem("Bắt đầu phát");
                _trayToggleRunItem.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() => OnStartStopClick(null, null)));

                _trayToggleAppMuteItem = new WinForms.ToolStripMenuItem("Tắt tiếng nhạc ứng dụng");
                _trayToggleAppMuteItem.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() => OnToggleAppMute(null, null)));

                _trayToggleMicMuteItem = new WinForms.ToolStripMenuItem("Tắt tiếng micro");
                _trayToggleMicMuteItem.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() => OnToggleMicMute(null, null)));

                _trayToggleAutoTuneItem = new WinForms.ToolStripMenuItem("Bật Auto-Tune");
                _trayToggleAutoTuneItem.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_autoTuneToggle != null) _autoTuneToggle.IsChecked = !(_autoTuneToggle.IsChecked == true);
                }));

                _trayToggleMonitorItem = new WinForms.ToolStripMenuItem("Bật nghe thử giọng");
                _trayToggleMonitorItem.Click += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_monitorToggle != null) _monitorToggle.IsChecked = !(_monitorToggle.IsChecked == true);
                }));

                var exitItem = new WinForms.ToolStripMenuItem("Thoát");
                exitItem.Click += (s, e) => Dispatcher.BeginInvoke(new Action(Close));

                menu.Items.Add(openItem);
                menu.Items.Add(new WinForms.ToolStripSeparator());
                menu.Items.Add(_trayToggleRunItem);
                menu.Items.Add(_trayToggleAppMuteItem);
                menu.Items.Add(_trayToggleMicMuteItem);
                menu.Items.Add(_trayToggleAutoTuneItem);
                menu.Items.Add(_trayToggleMonitorItem);
                menu.Items.Add(new WinForms.ToolStripSeparator());
                menu.Items.Add(exitItem);

                _trayIcon = new WinForms.NotifyIcon
                {
                    Icon = drawingIcon ?? System.Drawing.SystemIcons.Application,
                    Text = "MicMixer",
                    ContextMenuStrip = menu,
                    Visible = true
                };
                _trayIcon.DoubleClick += (s, e) => RestoreFromTray();
            }
            catch { }
        }

        public void RestoreFromTray()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (WindowState == WindowState.Minimized)
                    WindowState = WindowState.Normal;
                Show();
                Activate();
                Topmost = true;
                Topmost = false;
                Focus();
            }));
        }

        private void RegisterDeviceWatcher()
        {
            try
            {
                _deviceRefreshDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
                _deviceRefreshDebounce.Tick += (s, e) =>
                {
                    _deviceRefreshDebounce.Stop();
                    RefreshAudioDevices(preserveSelection: true);
                };
                _notifyEnumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                _notifyEnumerator.RegisterEndpointNotificationCallback(this);
            }
            catch { }
        }

        private void ScheduleDeviceRefresh()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_deviceRefreshDebounce != null)
                {
                    _deviceRefreshDebounce.Stop();
                    _deviceRefreshDebounce.Start();
                }
            }));
        }

        public int OnDeviceStateChanged(string deviceId, uint newState) { ScheduleDeviceRefresh(); return 0; }
        public int OnDeviceAdded(string pwstrDeviceId) { ScheduleDeviceRefresh(); return 0; }
        public int OnDeviceRemoved(string deviceId) { ScheduleDeviceRefresh(); return 0; }
        public int OnDefaultDeviceChanged(EDataFlow flow, ERole role, string defaultDeviceId) { ScheduleDeviceRefresh(); return 0; }
        public int OnPropertyValueChanged(string pwstrDeviceId, PROPERTYKEY key) { return 0; }

        private void OnWindowClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            try { _meterTimer?.Stop(); } catch { }
            try { _deviceRefreshDebounce?.Stop(); } catch { }
            try { _copyResetTimer?.Stop(); } catch { }
            try { SettingsStore.Save(_settings); } catch { }

            try
            {
                if (_notifyEnumerator != null)
                {
                    _notifyEnumerator.UnregisterEndpointNotificationCallback(this);
                    Marshal.ReleaseComObject(_notifyEnumerator);
                    _notifyEnumerator = null;
                }
            }
            catch { }

            try { _engine.Dispose(); } catch { }

            try
            {
                if (_trayIcon != null)
                {
                    _trayIcon.Visible = false;
                    _trayIcon.Dispose();
                    _trayIcon = null;
                }
            }
            catch { }
        }
    }
}
