using CommunityToolkit.Mvvm.ComponentModel;
using System;
using Microsoft.UI.Xaml;
using Windows.UI;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Services;
using WinUIMusicPlayer.Utils;

namespace WinUIMusicPlayer.DesktopLyrics
{
    /// <summary>
    /// 桌面歌词状态源（可绑定）：开关 / 锁定 / 样式 / 窗口边界。
    /// 托盘、播放条、悬浮窗统一读写本 VM 的 INPC 属性；开关/锁定 setter 驱动
    /// DesktopLyricsManager（仅窗口生命周期 + 落盘）；悬浮窗订阅 PropertyChanged
    /// 应用锁定（GWL_STYLE）与样式推送。样式快照由 RestoreFromSettings / 设置页提交整体刷新。
    /// 所有成员须在 UI 线程访问。
    /// </summary>
    public class DesktopLyricsViewModel : ObservableObject
    {
        public WinUIMusicPlayer.State.AppState State { get; }
        public DesktopLyricsViewModel(WinUIMusicPlayer.State.AppState state, MusicDatabaseService database, ShutdownCoordinator shutdown)
        {
            State = state;
            _database = database;
            shutdown.RegisterCleanup(() => State.DesktopLyrics.PropertyChanged -= OnSharedStateChanged);
            shutdown.RegisterCleanup(() => State.Preferences.PropertyChanged -= OnPreferencesChanged);
            State.DesktopLyrics.PropertyChanged += OnSharedStateChanged;
            State.Preferences.PropertyChanged += OnPreferencesChanged;
            State.Presentation.PropertyChanged += OnPresentationChanged;
            shutdown.RegisterCleanup(() => State.Presentation.PropertyChanged -= OnPresentationChanged);
        }

        private bool _restoring;
        private readonly MusicDatabaseService _database;
        private void OnSharedStateChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            OnPropertyChanged(e);
            if (e.PropertyName == nameof(Mode))
            {
                OnPropertyChanged(nameof(ModeName));
                OnPropertyChanged(nameof(IsFloatingMode));
                OnPropertyChanged(nameof(CanUseAdvancedEffects));
                OnPropertyChanged(nameof(CanCustomizeDesktopEffects));
                OnPropertyChanged(nameof(ShouldAutoHideOnPlayingDetail));
                OnPropertyChanged(nameof(AutoHideCurrentModeOnPlayingDetail));
                OnPropertyChanged(nameof(FontSizeHeaderText));
            }
            else if (e.PropertyName is nameof(AutoHideFloatingOnPlayingDetail) or nameof(AutoHideTaskbarOnPlayingDetail))
            {
                OnPropertyChanged(nameof(ShouldAutoHideOnPlayingDetail));
                OnPropertyChanged(nameof(AutoHideCurrentModeOnPlayingDetail));
            }
            if (e.PropertyName == nameof(IsKaraokeEnabled))
            {
                RefreshStyleFromSettings();
                OnPropertyChanged(nameof(CanUseAdvancedEffects));
                OnPropertyChanged(nameof(CanCustomizeDesktopEffects));
            }
            if (_restoring) return;
            switch (e.PropertyName)
            {
                case nameof(IsEnabled):
                    AppSettings.IsDesktopLyricsEnabled = IsEnabled;
                    EnsureBoundsLoaded();
                    if (IsEnabled) UpdateWindowVisibility();
                    else DesktopLyricsManager.CloseWindow();
                    PersistSettings();
                    break;
                case nameof(IsLocked):
                    AppSettings.IsDesktopLyricsLocked = IsLocked;
                    PersistSettings();
                    break;
                case nameof(AutoHideFloatingOnPlayingDetail):
                    AppSettings.AutoHideDesktopLyricsFloatingOnPlayingDetail = AutoHideFloatingOnPlayingDetail;
                    UpdateLegacyAutoHideSetting();
                    UpdateWindowVisibility();
                    PersistSettings();
                    break;
                case nameof(AutoHideTaskbarOnPlayingDetail):
                    AppSettings.AutoHideDesktopLyricsTaskbarOnPlayingDetail = AutoHideTaskbarOnPlayingDetail;
                    UpdateLegacyAutoHideSetting();
                    UpdateWindowVisibility();
                    PersistSettings();
                    break;
                case nameof(Mode):
                    AppSettings.DesktopLyricsMode = Mode.ToString();
                    DesktopLyricsManager.RecreateForMode();
                    UpdateWindowVisibility();
                    PersistSettings();
                    break;
                case nameof(IsMainWindowShown):
                case nameof(IsPlayingDetailVisible):
                    UpdateWindowVisibility();
                    break;
            }
        }

        public bool IsEnabled { get => State.DesktopLyrics.IsEnabled; set => State.DesktopLyrics.IsEnabled = value; }
        public bool IsLocked { get => State.DesktopLyrics.IsLocked; set => State.DesktopLyrics.IsLocked = value; }
        public bool IsKaraokeEnabled { get => State.DesktopLyrics.IsKaraokeEnabled; set => State.DesktopLyrics.IsKaraokeEnabled = value; }
        public bool AutoHideFloatingOnPlayingDetail { get => State.DesktopLyrics.AutoHideFloatingOnPlayingDetail; set => State.DesktopLyrics.AutoHideFloatingOnPlayingDetail = value; }
        public bool AutoHideTaskbarOnPlayingDetail { get => State.DesktopLyrics.AutoHideTaskbarOnPlayingDetail; set => State.DesktopLyrics.AutoHideTaskbarOnPlayingDetail = value; }
        public DesktopLyricsMode Mode { get => State.DesktopLyrics.Mode; set => State.DesktopLyrics.Mode = value; }
        public string ModeName => Mode.ToString();
        public bool IsFloatingMode => Mode == DesktopLyricsMode.Floating;
        public bool CanUseAdvancedEffects => IsKaraokeEnabled && (!IsFloatingMode || !Appearance.Vertical);
        public bool ReuseMainLyricsEffects
        {
            get => Appearance.ReuseMainLyricsEffects;
            set
            {
                if (ReuseMainLyricsEffects == value) return;
                Appearance = Appearance with { ReuseMainLyricsEffects = value };
            }
        }
        public bool CanCustomizeDesktopEffects => CanUseAdvancedEffects && !ReuseMainLyricsEffects;
        public bool ShowDesktopEffectDetails => !ReuseMainLyricsEffects;

        public string FontSizeHeaderText => ToolUtils.GetString("DesktopLyricsFontSizeShort");

        public bool TaskbarAutoFontSize
        {
            get => Appearance.TaskbarAutoFontSize;
            set
            {
                if (TaskbarAutoFontSize == value) return;
                if (!value)
                {
                    // 首次从自动切到手动时，预填当前自动算出的尺寸，避免字号突然跳变。
                    double currentAuto = Math.Round(DesktopLyricsStyle.ComputeTaskbarAutoFontSize(
                        TaskbarDesktopLyricsHost.GetPrimaryTaskbarHeightDip(),
                        State.Preferences.IsDesktopLyricsTranslationEnabled,
                        State.Preferences.IsDesktopLyricsPronunciationEnabled));
                    Appearance = Appearance with { TaskbarAutoFontSize = false, TaskbarFontSize = Math.Clamp(currentAuto, 10, 64) };
                }
                else
                {
                    Appearance = Appearance with { TaskbarAutoFontSize = true };
                }
            }
        }

        public bool CanEditTaskbarFontSize => !TaskbarAutoFontSize;

        public double TaskbarFontSizeValue
        {
            get => TaskbarAutoFontSize
                ? Math.Round(DesktopLyricsStyle.ComputeTaskbarAutoFontSize(
                    TaskbarDesktopLyricsHost.GetPrimaryTaskbarHeightDip(),
                    State.Preferences.IsDesktopLyricsTranslationEnabled,
                    State.Preferences.IsDesktopLyricsPronunciationEnabled))
                : Math.Clamp(Appearance.TaskbarFontSize, 10, 64);
            set
            {
                if (TaskbarAutoFontSize || !double.IsFinite(value)) return;
                double clamped = Math.Clamp(value, 10, 64);
                if (Math.Abs(Appearance.TaskbarFontSize - clamped) < 0.05) return;
                Appearance = Appearance with { TaskbarFontSize = clamped };
            }
        }

        public bool AutoHideCurrentModeOnPlayingDetail
        {
            get => ShouldAutoHideOnPlayingDetail;
            set
            {
                if (IsFloatingMode) AutoHideFloatingOnPlayingDetail = value;
                else AutoHideTaskbarOnPlayingDetail = value;
            }
        }

        private DesktopLyricsAppearance Appearance
        {
            get => State.Preferences.Lyrics.DesktopLyricsAppearance;
            set => State.Preferences.Lyrics.DesktopLyricsAppearance = value;
        }

        public bool AutoColor
        {
            get => Appearance.AutoColor;
            set
            {
                if (AutoColor == value) return;
                State.Preferences.IsDesktopLyricsCustomColorEnabled = true;
                Appearance = Appearance with { AutoColor = value };
            }
        }

        /// <summary>0=跟随背景（自适应黑白），1=自动配色（复用播放页），2=自定义。</summary>
        public int ColorSchemeIndex
        {
            get => AutoColor ? 1 : (State.Preferences.IsDesktopLyricsCustomColorEnabled ? 2 : 0);
            set
            {
                if (value is < 0 or > 2 || value == ColorSchemeIndex) return;
                switch (value)
                {
                    case 0:
                        State.Preferences.IsDesktopLyricsCustomColorEnabled = false;
                        if (Appearance.AutoColor) Appearance = Appearance with { AutoColor = false };
                        break;
                    case 1:
                        State.Preferences.IsDesktopLyricsCustomColorEnabled = true;
                        if (!Appearance.AutoColor) Appearance = Appearance with { AutoColor = true };
                        break;
                    case 2:
                        State.Preferences.IsDesktopLyricsCustomColorEnabled = true;
                        if (Appearance.AutoColor) Appearance = Appearance with { AutoColor = false };
                        break;
                }
            }
        }

        public bool CanChooseColors => ColorSchemeIndex == 2;
        public Color PlayedPickerColor
        {
            get => ColorSchemeIndex switch
            {
                1 => State.Presentation.LyricsAutomaticColor,
                0 => State.Preferences.IsDarkMode
                    ? Color.FromArgb(255, 255, 255, 255)
                    : Color.FromArgb(255, 32, 32, 32),
                _ => State.Preferences.DesktopLyricsColor,
            };
            set
            {
                if (!CanChooseColors || value == PlayedPickerColor) return;
                State.Preferences.IsDesktopLyricsCustomColorEnabled = true;
                State.Preferences.DesktopLyricsColor = value;
            }
        }
        public Color UnplayedPickerColor
        {
            get => ColorSchemeIndex == 2 && Appearance.UnplayedRgb is uint rgb
                ? FromRgb(rgb)
                : DesktopLyricsStyle.DeriveUnplayedColor(PlayedPickerColor);
            set
            {
                if (!CanChooseColors || value == UnplayedPickerColor) return;
                State.Preferences.IsDesktopLyricsCustomColorEnabled = true;
                Appearance = Appearance with { UnplayedRgb = (uint)((value.R << 16) | (value.G << 8) | value.B) };
            }
        }

        public bool Topmost
        {
            get => Appearance.Topmost;
            set => Appearance = Appearance with { Topmost = value };
        }
        public bool Outline
        {
            get => Appearance.Outline;
            set => Appearance = Appearance with { Outline = value };
        }
        public int OutlineIndex
        {
            get => Appearance.Outline ? 1 : 0;
            set { if (value is 0 or 1) Appearance = Appearance with { Outline = value == 1 }; }
        }
        public int LayoutDirection
        {
            get => Appearance.Vertical ? 1 : 0;
            set { if (value is 0 or 1) Appearance = Appearance with { Vertical = value == 1 }; }
        }
        public int LineLayout
        {
            get => Appearance.TwoLines ? 1 : 0;
            set { if (value is 0 or 1) Appearance = Appearance with { TwoLines = value == 1 }; }
        }
        public int AlignmentIndex
        {
            get => Math.Clamp(Appearance.AlignmentIndex, 0, 2);
            set { if (value is >= 0 and <= 2) Appearance = Appearance with { AlignmentIndex = value }; }
        }

        public DesktopLyricsStyle GetStyle(DesktopLyricsMode mode) => mode == DesktopLyricsMode.Taskbar
            ? Style.ForTaskbar(TaskbarAutoFontSize, TaskbarFontSizeValue)
            : Style;

        private static Color FromRgb(uint rgb) => Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

        private void OnPresentationChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (!AutoColor || e.PropertyName != nameof(State.Presentation.LyricsAutomaticColor)) return;
            RefreshStyleFromSettings();
            NotifyPickerColors();
        }

        private void NotifyPickerColors()
        {
            OnPropertyChanged(nameof(PlayedPickerColor));
            OnPropertyChanged(nameof(UnplayedPickerColor));
        }
        public bool IsMainWindowShown { get => State.DesktopLyrics.IsMainWindowShown; set => State.DesktopLyrics.IsMainWindowShown = value; }
        public bool IsPlayingDetailVisible { get => State.DesktopLyrics.IsPlayingDetailVisible; set => State.DesktopLyrics.IsPlayingDetailVisible = value; }

        private void UpdateWindowVisibility()
        {
            if (!IsEnabled || State.Lifecycle.Phase == AppPhase.Stopping) return;
            DesktopLyricsManager.SetWindowVisible(!(ShouldAutoHideOnPlayingDetail && IsPlayingDetailVisible && IsMainWindowShown));
        }

        public bool ShouldAutoHideOnPlayingDetail => Mode == DesktopLyricsMode.Taskbar
            ? AutoHideTaskbarOnPlayingDetail
            : AutoHideFloatingOnPlayingDetail;

        private void UpdateLegacyAutoHideSetting()
        {
            AppSettings.AutoHideDesktopLyricsOnPlayingDetail =
                AutoHideFloatingOnPlayingDetail && AutoHideTaskbarOnPlayingDetail;
        }

        private void OnPreferencesChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(State.Preferences.Lyrics.DesktopLyricsAppearance))
            {
                RefreshStyleFromSettings();
                OnPropertyChanged(nameof(AutoColor));
                OnPropertyChanged(nameof(ColorSchemeIndex));
                OnPropertyChanged(nameof(CanChooseColors));
                OnPropertyChanged(nameof(Topmost));
                OnPropertyChanged(nameof(Outline));
                OnPropertyChanged(nameof(OutlineIndex));
                OnPropertyChanged(nameof(LayoutDirection));
                OnPropertyChanged(nameof(LineLayout));
                OnPropertyChanged(nameof(AlignmentIndex));
                OnPropertyChanged(nameof(ReuseMainLyricsEffects));
                OnPropertyChanged(nameof(ShowDesktopEffectDetails));
                OnPropertyChanged(nameof(CanUseAdvancedEffects));
                OnPropertyChanged(nameof(CanCustomizeDesktopEffects));
                OnPropertyChanged(nameof(TaskbarAutoFontSize));
                OnPropertyChanged(nameof(CanEditTaskbarFontSize));
                OnPropertyChanged(nameof(TaskbarFontSizeValue));
                NotifyPickerColors();
            }
            else if (e.PropertyName is nameof(State.Preferences.IsDesktopLyricsCustomColorEnabled)
                or nameof(State.Preferences.IsDarkMode))
            {
                RefreshStyleFromSettings();
                OnPropertyChanged(nameof(ColorSchemeIndex));
                OnPropertyChanged(nameof(CanChooseColors));
                NotifyPickerColors();
            }
            else if (e.PropertyName == nameof(State.Preferences.DesktopLyricsColor))
            {
                RefreshStyleFromSettings();
                NotifyPickerColors();
            }
            else if (e.PropertyName is nameof(State.Preferences.IsDesktopLyricsTranslationEnabled)
                or nameof(State.Preferences.IsDesktopLyricsPronunciationEnabled))
            {
                RefreshStyleFromSettings();
                OnPropertyChanged(nameof(FontSizeHeaderText));
                OnPropertyChanged(nameof(TaskbarFontSizeValue));
            }
            else if (e.PropertyName is nameof(State.Preferences.DesktopLyricsFontSize)
                or nameof(State.Preferences.DesktopLyricsFontWeight)
                or nameof(State.Preferences.DesktopLyricsShadowAmount)
                or nameof(State.Preferences.UseIndependentDesktopLyricsFont)
                || (e.PropertyName is nameof(State.Preferences.ApplicationFontFamily) or nameof(State.Preferences.ApplicationChineseFontFamily) && !State.Preferences.UseIndependentDesktopLyricsFont)
                || (e.PropertyName is nameof(State.Preferences.DesktopLyricsFontFamily) or nameof(State.Preferences.DesktopLyricsChineseFontFamily) && State.Preferences.UseIndependentDesktopLyricsFont))
            {
                RefreshStyleFromSettings();
            }
            else if (!ReuseMainLyricsEffects && e.PropertyName is nameof(State.Preferences.IsDesktopLyricsGlowEnabled)
                or nameof(State.Preferences.IsDesktopLyricsCharFloatEnabled)
                or nameof(State.Preferences.IsDesktopLyricsCharScaleEnabled)
                or nameof(State.Preferences.DesktopLyricsLongSyllableThreshold)
                or nameof(State.Preferences.DesktopLyricsGlowAmount)
                or nameof(State.Preferences.DesktopLyricsCharFloatAmount)
                or nameof(State.Preferences.DesktopLyricsCharScaleAmount))
            {
                RefreshStyleFromSettings();
            }
            else if (ReuseMainLyricsEffects && e.PropertyName is nameof(State.Preferences.EnableAdvancedLyricsEffect)
                or nameof(State.Preferences.GlowAmount)
                or nameof(State.Preferences.CharFloatAmount)
                or nameof(State.Preferences.CharScaleAmount)
                or nameof(State.Preferences.LongSyllableThreshold))
            {
                RefreshStyleFromSettings();
            }
        }

        private DesktopLyricsStyle _style;
        private SaveDesktopLyricsState _boundsState = new();
        private bool _boundsLoaded;

        /// <summary>样式快照（悬浮窗监听变化推送渲染器；RestoreFromSettings / 设置页提交时整体更新）。</summary>
        public DesktopLyricsStyle Style { get => _style; set => SetProperty(ref _style, value); }

        /// <summary>窗口边界状态（可变模型：窗口拖动/缩放时就地更新字段，落盘经 <see cref="PersistBounds"/>）。</summary>
        public SaveDesktopLyricsState BoundsState => _boundsState;

        /// <summary>启动恢复（AppInitializerService 在初始化完成后调用）：
        /// 边界/样式/开关/锁定取自持久层与 AppSettings，启用则建窗。直接置字段避免 setter 副作用重复落盘。</summary>
        public void RestoreFromSettings()
        {
            EnsureBoundsLoaded();
            _restoring = true;
            try
            {
                IsEnabled = AppSettings.IsDesktopLyricsEnabled;
                IsLocked = AppSettings.IsDesktopLyricsLocked;
                IsKaraokeEnabled = AppSettings.IsDesktopLyricsKaraokeEnabled;
                AutoHideFloatingOnPlayingDetail = AppSettings.AutoHideDesktopLyricsFloatingOnPlayingDetail;
                AutoHideTaskbarOnPlayingDetail = AppSettings.AutoHideDesktopLyricsTaskbarOnPlayingDetail;
                Mode = Enum.TryParse(AppSettings.DesktopLyricsMode, ignoreCase: true, out DesktopLyricsMode mode) &&
                       mode is DesktopLyricsMode.Floating or DesktopLyricsMode.Taskbar
                    ? mode
                    : DesktopLyricsMode.Floating;
            }
            finally { _restoring = false; }
            RefreshStyleFromSettings();
            UpdateWindowVisibility();
        }

        /// <summary>设置页样式变更提交后调用（防抖定时器合并多次变更）。</summary>
        public void RefreshStyleFromSettings() => Style = BuildStyleFromSettings();

        /// <summary>同步落盘窗口边界。仅在窗口关闭 / 恢复默认边界 / 退出时调用；
        /// 拖动过程中的位置变化只在内存更新（窗口 OnAppWindowChanged），不落盘。</summary>
        public void PersistBounds()
        {
            EnsureBoundsLoaded();
            try
            {
                _database.SaveDesktopLyricsState(BoundsState);
            }
            catch
            {
                // 退出阶段服务可能已释放
            }
        }

        private void PersistSettings()
        {
            try
            {
                // 启动水合期间 GetSettingsAsync 回填开关会走到这里，此时全量落盘会把
                // 尚未加载完的设置写成默认值，故初始化完成前只更新内存不写盘
                if (!State.Lifecycle.IsReady) return;
                _ = _database.SaveSettingAsync();
            }
            catch
            {
                // 退出阶段服务可能已释放，忽略
            }
        }

        private void EnsureBoundsLoaded()
        {
            if (_boundsLoaded) return;
            _boundsLoaded = true;
            try
            {
                _boundsState = _database.LoadDesktopLyricsState();
            }
            catch
            {
                _boundsState = new SaveDesktopLyricsState();
            }
        }

        private DesktopLyricsStyle BuildStyleFromSettings()
        {
            bool reuse = Appearance.ReuseMainLyricsEffects;
            bool mainEffects = State.Preferences.EnableAdvancedLyricsEffect;
            return new(
                State.Preferences.DesktopLyricsFontSize,
                State.Preferences.EffectiveDesktopLyricsFontFamilyName,
                PlayedPickerColor,
                State.Preferences.DesktopLyricsFontWeight,
                State.Preferences.IsDesktopLyricsTranslationEnabled,
                State.Preferences.IsDesktopLyricsPronunciationEnabled,
                reuse ? mainEffects : State.Preferences.IsDesktopLyricsGlowEnabled,
                reuse ? mainEffects : State.Preferences.IsDesktopLyricsCharFloatEnabled,
                reuse ? mainEffects : State.Preferences.IsDesktopLyricsCharScaleEnabled,
                reuse ? State.Preferences.LongSyllableThreshold : State.Preferences.DesktopLyricsLongSyllableThreshold,
                reuse ? State.Preferences.GlowAmount : State.Preferences.DesktopLyricsGlowAmount,
                reuse ? State.Preferences.CharFloatAmount : State.Preferences.DesktopLyricsCharFloatAmount,
                reuse ? State.Preferences.CharScaleAmount : State.Preferences.DesktopLyricsCharScaleAmount,
                ColorSchemeIndex != 0,
                State.Preferences.DesktopLyricsShadowAmount)
            {
                UnplayedColor = ColorSchemeIndex == 2 && Appearance.UnplayedRgb is uint rgb ? FromRgb(rgb) : null,
                Topmost = Topmost,
                Outline = Outline,
                Vertical = Appearance.Vertical,
                TwoLines = Appearance.TwoLines,
                Karaoke = IsKaraokeEnabled,
                Alignment = AlignmentIndex switch
                {
                    0 => TextAlignment.Left,
                    2 => TextAlignment.Right,
                    _ => TextAlignment.Center,
                },
                TaskbarAutoFontSize = Appearance.TaskbarAutoFontSize,
                TaskbarFontSize = Math.Clamp(Appearance.TaskbarFontSize, 10, 64),
            };
        }
    }
}
