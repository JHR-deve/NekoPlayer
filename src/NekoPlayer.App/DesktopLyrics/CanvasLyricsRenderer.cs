using AnimatedWin2dControls.Controls.AnimatedLyricsLineControl;
using AnimatedWin2dControls.Interop;
using AnimatedWin2dControls.Controls.AnimatedLyricsLineControl.Advance;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using Windows.Foundation;
using Windows.UI;

namespace WinUIMusicPlayer.DesktopLyrics
{
    /// <summary>
    /// Win2D 逐字歌词渲染器（薄宿主）：只渲染当前一行 + 翻译，单行块垂直居中，逐字扫光 +
    /// 发光/字浮/字缩动效（经 LyricsAnimator 驱动，触发语义与主界面一致）。
    /// 直接组装 External 库内部件（RenderLyricsLine / LyricsLineRenderer / LyricsLayoutManager /
    /// LyricsAnimator，均零静态总线依赖、全参数注入），绕开 LyricsRenderCoordinator 的整页滚动逻辑；
    /// 样式完全来自 <see cref="DesktopLyricsStyle"/>（不消费主界面 LyricsSettingsBus），
    /// 数据经 <see cref="IDesktopLyricsRenderer"/> 的 Set* 由宿主窗口推送（总线转发零改动）。
    /// 描边由共享库绘制。可读性保障：环境自适应取色（按背景切黑/白文字色）+
    /// 文字色反相的软阴影（本类自建 CanvasCommandList 剪影 + GaussianBlurEffect，零共享库改动）。
    /// 线程模型：CanvasAnimatedControl 的 Update/Draw 在渲染线程回调，Set* 在 UI 线程调用；
    /// 与 LyricsRenderCoordinator 相同，仅依赖字段原子赋值传递状态，不持锁
    /// （Set* 只写字段/标志，Win2D 资源的全部创建与释放都在 Update/Draw 回调内）。
    /// </summary>
    public sealed class CanvasLyricsRenderer : IDesktopLyricsRenderer
    {
        private const double SyncThresholdMs = 500;   // 内部时钟与外部观测的硬同步阈值（seek/大跳才触发）
        private const double SecondaryOpacity = 0.6;  // 翻译行透明度（与文本渲染器 TransOpacity 一致）
        private const int TargetFrameRate = 60;
        private const string DefaultFontFamily = "Segoe UI";

        // 逐字动效量值（是否启用/强度/长音节阈值均由样式控制）：默认取主界面默认
        // （GlowAmount=5px / CharFloatAmount=5px / CharScaleAmount=110%→1.1）
        private const double FloatDurationMs = 450;

        private readonly CanvasAnimatedControl _canvas = new() { ClearColor = Colors.Transparent };
        private readonly object _renderGate = new();
        private FrameEventSubscription? _updateSubscription;
        private FrameEventSubscription? _drawSubscription;
        private readonly LyricsLineRenderer _lineRenderer = new();
        private readonly LyricsAnimator _animator = new();
        private readonly List<RenderLyricsLine> _renderLineList = [];   // 单元素列表，供动画器驱动当前行
        private readonly ValueTransition<double> _scrollTransitionStub =
            new(0, EasingHelper.GetInterpolatorByEasingType<double>(EasingType.Sine), 0.3);   // 动画器读取时长/插值器用，本宿主无滚动
        private int _animationVersion;
        private bool _lineJustRebuilt;

        private List<LyricLine>? _lyrics;
        private RenderLyricsLine? _currentLine;   // 仅当前行的 Win2D 资源；切行/样式/尺寸变化时整体重建
        private int _currentIndex = -1;
        private bool _lyricsChanged;
        private bool _layoutDirty = true;
        private double _lastLayoutWidth;
        private double _lastLayoutHeight;

        private double _internalTimeMs;
        private bool _timeSyncValid;
        private long _lastTotalMs;
        private double _offsetMs;
        private bool _isPlaying;

        private double _fontSize = 36;
        private string _fontFamily = DefaultFontFamily;
        private Color _color = Colors.White;
        private Color _unplayedColor = Colors.Gray;
        private CanvasHorizontalAlignment _alignment = CanvasHorizontalAlignment.Center;
        private bool _outline, _twoLines, _taskbarMode, _taskbarAutoFontSize, _hasAuxiliaryTracks;
        private CanvasCommandList? _nextLine;
        private StyleUpdate? _pendingStyle;
        private double _nextLineHeight;
        private int StrokeWidth => _outline ? 2 : 0;
        private sealed record StyleUpdate(DesktopLyricsStyle Style);
        private int _fontWeight = 400;
        private bool _showTranslation = true;
        private bool _showPronunciation = true;
        private bool _glow = true;
        private bool _charFloat = true;
        private bool _charScale = true;
        private double _longSyllableThreshold = 700;
        private double _glowAmountPx = 5.0;
        private double _floatAmountPx = 5.0;
        private double _scaleFactor = 1.10;
        private double _effectiveGlowAmountPx = 5.0;
        private double _effectiveFloatAmountPx = 5.0;
        private double _effectiveScaleFactor = 1.10;
        private double _taskbarPanX;
        // 阴影强度（0–2，= 滑块百分比 / 50）：≤1 单层绘制（alpha = 强度），
        // >1 叠加第二遍（alpha = 强度-1）——整体不透明度上限 1，超过部分靠二次叠加加深光晕
        private double _shadowStrength = 0.0;
        private bool _disposed;

        // 反相软阴影（渲染线程持有，随行重建创建/释放，见 RebuildLine/DisposeCurrentLine）。
        // 主文本按字符垂直分条记录剪影（CharShadowSlice），绘制时以与共享库填充完全相同的
        // dest 映射逐字符绘制——阴影跟随字浮/字缩动效；无字符信息时退回整行剪影；
        // 翻译行无逐字动效，恒为整行剪影。画笔共享一个，每帧改色（阴影色 = 文字色反相），
        // 换色无需重建。命令列表惰性求值依赖 TextLayout 存活，二者同生命周期
        private CanvasSolidColorBrush? _shadowBrush;
        private List<CharShadowSlice>? _charSlices;
        private CanvasCommandList? _primaryWholeShadowList;
        private GaussianBlurEffect? _primaryWholeShadowBlur;
        private CanvasCommandList? _secondaryShadowList;
        private GaussianBlurEffect? _secondaryShadowBlur;
        private CanvasCommandList? _pronunciationShadowList;
        private GaussianBlurEffect? _pronunciationShadowBlur;

        private sealed record CharShadowSlice(RenderLyricsChar Char, CanvasCommandList List, GaussianBlurEffect Blur);

        /// <summary>跨线程文本边界盒：RebuildLine 在渲染线程写入、UI 线程读取。
        /// 用不可变引用的原子赋值传递（Nullable&lt;Rect&gt; 结构体直接跨线程读会有撕裂风险）。</summary>
        private sealed class TextBoundsBox
        {
            public TextBoundsBox(Rect value) => Value = value;
            public Rect Value { get; }
        }

        private volatile TextBoundsBox? _lastTextBounds;

        /// <summary>最近一次实际绘制的文本区域（元素坐标 DIP，主文本+翻译合并边界）；null = 当前无文本。</summary>
        public Rect? LastTextBounds => _lastTextBounds?.Value;

        public CanvasLyricsRenderer(int frameRate = TargetFrameRate)
        {
            _canvas.TargetElapsedTime = TimeSpan.FromSeconds(1.0 / frameRate);
            _canvas.CreateResources += OnCanvasCreateResources;
            _updateSubscription = FrameEventSubscription.SubscribeUpdate(_canvas, OnCanvasUpdate);
            try { _drawSubscription = FrameEventSubscription.SubscribeDraw(_canvas, OnCanvasDraw); }
            catch
            {
                _updateSubscription.Dispose();
                _updateSubscription = null;
                throw;
            }
        }

        public UIElement Content => _canvas;

        public void SetStyle(DesktopLyricsStyle style) => Volatile.Write(ref _pendingStyle, new StyleUpdate(style));

        private void ApplyStyle(DesktopLyricsStyle style)
        {
            _fontSize = Math.Clamp(style.FontSize, 8, 300);
            _fontFamily = string.IsNullOrEmpty(style.FontFamily) ? DefaultFontFamily : style.FontFamily;
            _color = style.Color;
            _unplayedColor = style.UnplayedFill;
            _alignment = style.Alignment switch
            {
                TextAlignment.Left => CanvasHorizontalAlignment.Left,
                TextAlignment.Right => CanvasHorizontalAlignment.Right,
                _ => CanvasHorizontalAlignment.Center,
            };
            _outline = style.Outline;
            _twoLines = style.TwoLines;
            _taskbarMode = style.TaskbarMode;
            _taskbarAutoFontSize = style.TaskbarAutoFontSize;
            _fontWeight = Math.Clamp(style.FontWeight, 100, 900);
            _showTranslation = style.ShowTranslation;
            _showPronunciation = style.ShowPronunciation;
            _glow = style.Glow;
            _charFloat = style.CharFloat;
            _charScale = style.CharScale;
            _longSyllableThreshold = Math.Clamp(style.LongSyllableThreshold, 0, 5000);
            _glowAmountPx = Math.Clamp(style.GlowAmount, 0, 10);
            _floatAmountPx = Math.Clamp(style.CharFloatAmount, 0, 10);
            _scaleFactor = Math.Clamp(style.CharScaleAmount, 50, 150) / 100.0;
            _effectiveGlowAmountPx = _glowAmountPx;
            _effectiveFloatAmountPx = _floatAmountPx;
            _effectiveScaleFactor = _scaleFactor;
            bool shadowWasEnabled = _shadowStrength > 0;
            _shadowStrength = Math.Clamp(style.ShadowAmount, 0, 100) / 50.0;
            // 阴影开↔关切换需重建/丢弃剪影资源；仅强度变化不改资源，逐帧生效（同颜色）
            if ((_shadowStrength > 0) != shadowWasEnabled)
                _layoutDirty = true;
            // 字号/字体/字重/翻译都影响布局，统一标记下帧重建（颜色/动效开关不触发，逐帧生效）
            _layoutDirty = true;
        }

        public void SetLyrics(IList<LyricLine>? lyrics)
        {
            _lyrics = lyrics as List<LyricLine> ?? (lyrics is null ? null : [.. lyrics]);
            _lyricsChanged = true;
        }

        public void SetPlaybackTime(long totalMs) => _lastTotalMs = totalMs;

        public void SetOffset(double offsetMs) => _offsetMs = offsetMs;

        public void SetSuspended(bool suspended)
        {
            if (!suspended) _timeSyncValid = false;
            _canvas.Paused = suspended;
        }

        public void SetIsPlaying(bool isPlaying)
        {
            if (_isPlaying == isPlaying) return;
            _isPlaying = isPlaying;
            if (isPlaying) _timeSyncValid = false;   // 恢复播放：下帧硬同步内部时钟（coordinator ResetTimeSync 同款）
        }

        public void Dispose()
        {
            // 与 Draw/CreateResources 共用屏障：Paused/解绑本身不代表当前绘制已退出。
            lock (_renderGate)
            {
                if (_disposed) return;
                _disposed = true;
            }
            _canvas.Paused = true;
            var draw = _drawSubscription;
            var update = _updateSubscription;
            _drawSubscription = null;
            _updateSubscription = null;
            try
            {
                try { draw?.Dispose(); }
                finally { update?.Dispose(); }
            }
            finally
            {
                _canvas.CreateResources -= OnCanvasCreateResources;
                try
                {
                    lock (_renderGate)
                    {
                        DisposeCurrentLine();
                        _lineRenderer.Line = null;
                        _lyrics = null;
                    }
                }
                finally { _canvas.RemoveFromVisualTree(); }
            }
        }

        // ── Canvas 回调（渲染线程） ──────────────────────────────────────────

        private void OnCanvasCreateResources(CanvasAnimatedControl sender, Microsoft.Graphics.Canvas.UI.CanvasCreateResourcesEventArgs args)
        {
            lock (_renderGate)
            {
                if (_disposed) return;
                // 设备重建与关闭也走同一屏障，防止迟到回调重建已退休的资源。
                DisposeCurrentLine();
                _currentIndex = -1;
                _layoutDirty = true;
            }
        }

        private void OnCanvasUpdate(TimeSpan elapsedTime)
        {
            lock (_renderGate)
            {
                if (_disposed) return;
                UpdateCore(_canvas, elapsedTime);
            }
        }

        private void UpdateCore(ICanvasAnimatedControl sender, TimeSpan elapsedTime)
        {
            try
            {
                if (_lyricsChanged)
                {
                    DisposeCurrentLine();
                    _currentIndex = -1;
                    _lyricsChanged = false;
                    _layoutDirty = true;
                }

                if (Interlocked.Exchange(ref _pendingStyle, null) is { } update)
                    ApplyStyle(update.Style);

                // 时间平滑：播放中内部时钟按帧自增（60fps 平滑），仅当外部观测与内部时钟的
                // 偏差超阈值（seek/大跳）才硬同步。注意不能用"相邻帧外部增量"作判据
                // （coordinator 同款写法）：桌面歌词消费的进度快照是底层 250ms 轮询的阶梯值，
                // 相邻帧增量恰好 ≈250ms，会频繁误触发硬同步把扫光钳成阶梯跳变。暂停时直接跟随外部时间。
                double externalTimeMs = _lastTotalMs;
                if (_isPlaying)
                {
                    if (!_timeSyncValid || Math.Abs(externalTimeMs - _internalTimeMs) > SyncThresholdMs)
                        _internalTimeMs = externalTimeMs;
                    else
                        _internalTimeMs += elapsedTime.TotalMilliseconds;
                    _timeSyncValid = true;
                }
                else
                {
                    _internalTimeMs = externalTimeMs;
                    _timeSyncValid = true;
                }
                double currentTimeMs = _internalTimeMs - _offsetMs;

                int newIndex = FindCurrentLineIndex(currentTimeMs);
                bool lineChanged = newIndex != _currentIndex;
                _currentIndex = newIndex;

                double width = _canvas.Size.Width;
                double height = _canvas.Size.Height;
                bool sizeChanged = Math.Abs(width - _lastLayoutWidth) > 0.5 || Math.Abs(height - _lastLayoutHeight) > 0.5;
                if (_layoutDirty || lineChanged || sizeChanged)
                    RebuildLine(sender, newIndex, width, height);

                // 逐字动效（发光/字浮/字缩）、逐字符"正在播放"标记与透明度过渡统一交给
                // LyricsAnimator 驱动（触发语义与主界面一致）：单元素列表 = 当前播放行。
                // 字符标记缺失会让 ComputeRegionPlayedWidth 丢失字符内分数进度（扫光按整字符跳变）。
                if (_renderLineList.Count > 0)
                {
                    _animationVersion++;
                    _animator.UpdateLines(
                        _renderLineList,
                        startIndex: 0,
                        endIndex: 0,
                        primaryPlayingLineIndex: 0,
                        lyricsWidth: width,
                        lyricsHeight: height,
                        targetYScrollOffset: 0,
                        playingLineTopOffsetFactor: 0.5,
                        isLyricsBlurEffectEnabled: false,
                        isLyricsOutOfSightEffectEnabled: false,
                        isLyricsFadeOutEffectEnabled: false,
                        unplayedPrimaryOpacity: 1.0,   // 未播放填充不透明（压暗预混进颜色，见 UnplayedOpacity 注释）
                        playedPrimaryOpacity: 1.0,
                        secondaryOpacity: SecondaryOpacity,
                        isLyricsGlowEffectEnabled: _glow,
                        lyricsGlowEffectAmount: _effectiveGlowAmountPx,
                        lyricsGlowEffectLongSyllableDuration: _longSyllableThreshold,
                        isLyricsFloatAnimationEnabled: _charFloat,
                        lyricsFloatAnimationAmount: _effectiveFloatAmountPx,
                        lyricsFloatAnimationDuration: FloatDurationMs,
                        isLyricsScaleEffectEnabled: _charScale,
                        lyricsScaleEffectAmount: _effectiveScaleFactor,
                        lyricsScaleEffectLongSyllableDuration: _longSyllableThreshold,
                        blurAmountMax: 0,
                        canvasYScrollTransition: _scrollTransitionStub,
                        elapsedTime: elapsedTime,
                        isMouseScrolling: false,
                        isMouseScrollingChanged: false,
                        isLayoutChanged: _lineJustRebuilt,
                        isPrimaryPlayingLineChanged: lineChanged,
                        currentPositionMs: currentTimeMs,
                        animationVersion: _animationVersion);
                    UpdateTaskbarPanX(_renderLineList[0], currentTimeMs, width, elapsedTime, snap: _lineJustRebuilt);
                }
                else
                {
                    _taskbarPanX = 0;
                }
                _lineJustRebuilt = false;
            }
            catch (Exception)
            {
                // 渲染线程异常绝不允许逃逸（逃逸 = 进程终止，见 Dispose 注释）；标记重建，下一帧重试
                _layoutDirty = true;
            }
        }

        private void OnCanvasDraw(CanvasDrawContext ds)
        {
            lock (_renderGate)
            {
                if (_disposed) return;
                DrawCore(_canvas, ds);
            }
        }

        private void DrawCore(ICanvasAnimatedControl sender, CanvasDrawContext ds)
        {
            ds.Clear(Colors.Transparent);

            var line = _currentLine;
            if (line?.PrimaryTextLayout is null) return;
            if (line.PrimaryTextLayout.LayoutBounds.Width <= 0) return;

            double currentTimeMs = _internalTimeMs - _offsetMs;

            try
            {
                // 缓存（含 UnplayedComposite）在 MeasureAndArrange 时被释放，惰性重建必须先于判空；
                line.EnsureCaches(sender, StrokeWidth);
                if (line.CachedFill is null || line.UnplayedComposite is null) return;

                if (line.UnplayedFillTint != null)
                    line.UnplayedFillTint.Color = _color;   // 发音/翻译行与暂停态的填充色


                // 单行块垂直居中：MeasureAndArrange 自上而下定位，BottomRightPosition.Y 即块高；
                // 任务栏单轨手调超大字号时允许负居中偏移，避免底端字形集中被裁。
                double rawOffsetY = (_canvas.Size.Height - line.BottomRightPosition.Y - _nextLineHeight) / 2;
                float offsetY = (float)(_taskbarMode && !_hasAuxiliaryTracks ? rawOffsetY : Math.Max(0, rawOffsetY));
                float offsetX = _taskbarMode ? (float)_taskbarPanX : 0f;
                var prevTransform = ds.Transform;
                ds.Transform *= Matrix3x2.CreateTranslation(offsetX, offsetY);

                // 反相软阴影垫底（与文字同一坐标系），其后共享库绘制填充文字
                DrawTextShadow(ds);

                _lineRenderer.IsPlaying = line.GetIsHighlighted(currentTimeMs);
                _lineRenderer.CurrentProgressMs = currentTimeMs;
                _lineRenderer.Line = line;
                _lineRenderer.PlayedFillColor = _color;
                _lineRenderer.UnplayedFillColor = _unplayedColor;
                _lineRenderer.IsStrokeEnabled = _outline;
                if (line.UnplayedStrokeTint is { } stroke)
                    stroke.Color = DesktopLyricsShadow.Invert(_color);
                _lineRenderer.IsGlowEnabled = _glow;
                _lineRenderer.IsScaleEnabled = _charScale;
                _lineRenderer.IsFloatEnabled = _charFloat;

                _lineRenderer.Draw(sender, ds);
                if (_nextLine is { } next)
                    ds.DrawImage(next, new Vector2(20, line.BottomRightPosition.Y + 5));
                ds.Transform = prevTransform;
            }
            catch (ObjectDisposedException)
            {
                // 设备丢失（coordinator 同款兜底）：弃缓存，下帧经 _layoutDirty 重建
                line.DisposeCaches();
                _layoutDirty = true;
            }
            catch (Exception)
            {
                // 渲染线程异常绝不允许逃逸（逃逸 = 进程终止，见 Dispose 注释）；标记重建，下一帧重试
                _layoutDirty = true;
            }
        }

        // ── 行构建与释放 ─────────────────────────────────────────────────────


        /// <summary>重建当前行的数据与 Win2D 布局资源（切行/样式/尺寸/设备重建时调用）。</summary>
        private void RebuildLine(ICanvasResourceCreator resourceCreator, int index, double width, double height)
        {
            DisposeCurrentLine();
            _lastLayoutWidth = width;
            _lastLayoutHeight = height;
            // 画布尚未完成首次布局（Size 仍为 0）时不建布局，保持 _layoutDirty 等有效尺寸后重建，
            // 避免 CanvasTextLayout 收到负的可用宽度（MeasureAndArrange 内部要扣 40px 左右留白）
            if (width < 60 || height < 20)
            {
                _layoutDirty = true;
                return;
            }
            _layoutDirty = false;   // 尺寸有效，本次布局已消费脏标记
            if (index < 0 || _lyrics is null || index >= _lyrics.Count) return;

            try
            {
                var line = new RenderLyricsLine();
                line.LoadFromLyricLine(_lyrics[index], _lyrics[index].EndMs);
                int primaryFontSize;
                int translatedFontSize;
                if (_taskbarMode && _taskbarAutoFontSize)
                {
                    bool hasTrans = _showTranslation && !string.IsNullOrWhiteSpace(_lyrics[index].TransLateText);
                    bool hasPron = _showPronunciation && !string.IsNullOrWhiteSpace(_lyrics[index].PronunciationText);
                    double effectiveFontSize = DesktopLyricsStyle.ComputeTaskbarAutoFontSize(height, hasTrans, hasPron);
                    primaryFontSize = Math.Max(10, (int)Math.Round(effectiveFontSize));
                    translatedFontSize = _showTranslation ? Math.Max(8, (int)Math.Round(primaryFontSize * 0.7)) : 0;
                }
                else if (_taskbarMode)
                {
                    primaryFontSize = Math.Max(10, (int)Math.Round(_fontSize));
                    translatedFontSize = _showTranslation ? Math.Max(8, (int)Math.Round(primaryFontSize * 0.7)) : 0;
                }
                else
                {
                    primaryFontSize = (int)_fontSize;
                    translatedFontSize = _showTranslation ? (int)(_fontSize * 0.7) : 0;   // 0 = 不建翻译布局（ShowTranslation 关）
                }

                LyricsLayoutManager.MeasureAndArrange(
                    resourceCreator,
                    [line],
                    primaryFontSize,
                    translatedFontSize,
                    _fontFamily,
                    _alignment,
                    width,
                    height,
                    StrokeWidth,
                    _fontWeight,
                    showTranslation: _showTranslation,
                    showPronunciation: _showPronunciation,
                    preserveFloatTransitions: _charFloat,
                    noWrap: _taskbarMode);

                if (_taskbarMode && _taskbarAutoFontSize && line.PrimaryTextLayout is { } measured)
                {
                    double availW = Math.Max(40, width - 40);
                    double availH = Math.Max(18, height - 4);
                    double measuredW = measured.LayoutBounds.Width;
                    double measuredH = line.BottomRightPosition.Y;
                    double widthScale = measuredW > availW ? availW / measuredW : 1.0;
                    double heightScale = measuredH > availH ? availH / measuredH : 1.0;
                    double fitScale = Math.Min(widthScale, heightScale);
                    if (fitScale < 0.96)
                    {
                        int fittedSize = Math.Max(10, (int)Math.Floor(primaryFontSize * fitScale));
                        if (fittedSize < primaryFontSize)
                        {
                            primaryFontSize = fittedSize;
                            translatedFontSize = _showTranslation ? Math.Max(8, (int)Math.Round(primaryFontSize * 0.7)) : 0;
                            LyricsLayoutManager.MeasureAndArrange(
                                resourceCreator,
                                [line],
                                primaryFontSize,
                                translatedFontSize,
                                _fontFamily,
                                _alignment,
                                width,
                                height,
                                StrokeWidth,
                                _fontWeight,
                                showTranslation: _showTranslation,
                                showPronunciation: _showPronunciation,
                                preserveFloatTransitions: _charFloat,
                                noWrap: true);
                        }
                    }
                }

                _hasAuxiliaryTracks = _taskbarMode
                    && ((line.TranslationLayer.Reveal.Value > 0.001 && line.TranslationLayer.Layout is not null)
                        || (line.PronunciationLayer.Reveal.Value > 0.001 && line.PronunciationLayer.Layout is not null));

                if (_taskbarMode)
                {
                    double verticalMargin = Math.Max(0, (height - line.BottomRightPosition.Y) / 2);
                    _effectiveFloatAmountPx = _floatAmountPx > 0
                        ? Math.Min(_floatAmountPx, Math.Max(1.5, verticalMargin * 0.7))
                        : 0;
                    _effectiveGlowAmountPx = _glowAmountPx > 0
                        ? Math.Min(_glowAmountPx, Math.Max(2.5, verticalMargin * 0.85))
                        : 0;
                    _effectiveScaleFactor = _scaleFactor > 1.0
                        ? 1.0 + Math.Min(_scaleFactor - 1.0, Math.Max(0.04, verticalMargin / Math.Max(16.0, primaryFontSize) * 0.35))
                        : _scaleFactor;
                }
                else
                {
                    _effectiveFloatAmountPx = _floatAmountPx;
                    _effectiveGlowAmountPx = _glowAmountPx;
                    _effectiveScaleFactor = _scaleFactor;
                }

                if (_twoLines && index + 1 < _lyrics.Count)
                {
                    var (nextPrimaryFont, nextChineseFont) = AnimatedWin2dControls.CompositeFontHelper.Split(_fontFamily);
                    using var format = new CanvasTextFormat
                    {
                        FontFamily = nextPrimaryFont,
                        FontSize = (float)(_fontSize * 0.8),
                        FontWeight = new Windows.UI.Text.FontWeight { Weight = (ushort)_fontWeight },
                        HorizontalAlignment = _alignment,
                    };
                    string text = TextBlockLyricsRenderer.ConcatWords(_lyrics[index + 1].Words);
                    if (text.Length > 0)
                    {
                        using var layout = new CanvasTextLayout(resourceCreator, text, format, (float)(width - 40), 0);
                        AnimatedWin2dControls.CompositeFontHelper.ApplyChineseFontRuns(layout, text, nextChineseFont);
                        _nextLine = new CanvasCommandList(resourceCreator);
                        using var drawing = _nextLine.CreateDrawingSession();
                        drawing.DrawTextLayout(layout, Vector2.Zero, _unplayedColor);
                        _nextLineHeight = layout.LayoutBounds.Height + 5;
                    }
                }
                ReportTextBounds(line, width, height);
                line.PlayedPrimaryOpacityTransition.Start(1.0);
                line.UnplayedPrimaryOpacityTransition.Start(1.0);
                line.SecondaryOpacityTransition.Start(SecondaryOpacity);
                _currentLine = line;
                RebuildShadowResources(resourceCreator);
                _renderLineList.Add(line);
                _lineJustRebuilt = true;
            }
            catch (ObjectDisposedException)
            {
                DisposeCurrentLine();
                _layoutDirty = true;
            }
        }

        /// <summary>任务栏模式下当不折行文本超出可视宽度时，平滑横向跟随当前逐字扫光位置。</summary>
        private void UpdateTaskbarPanX(RenderLyricsLine line, double currentTimeMs, double width, TimeSpan elapsedTime, bool snap)
        {
            if (!_taskbarMode || line.PrimaryTextLayout is null)
            {
                _taskbarPanX = 0;
                return;
            }
            var bounds = line.PrimaryTextLayout.LayoutBounds;
            double availW = Math.Max(40, width - 40);
            if (bounds.Width <= availW)
            {
                _taskbarPanX = 0;
                return;
            }

            double textLeft = line.PrimaryPosition.X + bounds.X;
            double textRight = textLeft + bounds.Width;
            double maxPanX = 20.0 - textLeft;
            double minPanX = (width - 20.0) - textRight;
            double lo = Math.Min(minPanX, maxPanX);
            double hi = Math.Max(minPanX, maxPanX);
            double sweepX = ComputeSweepHeadX(line, currentTimeMs, textLeft, textRight);
            double targetPanX = Math.Clamp(width * 0.5 - sweepX, lo, hi);
            if (snap)
                _taskbarPanX = targetPanX;
            else
                _taskbarPanX += (targetPanX - _taskbarPanX) * Math.Clamp(elapsedTime.TotalSeconds * 8.0, 0.0, 1.0);
        }

        private static double ComputeSweepHeadX(RenderLyricsLine line, double currentTimeMs, double textLeft, double textRight)
        {
            if (!line.IsPrimaryHasRealSyllableInfo || line.PrimaryRenderChars.Count == 0)
            {
                double progress = Math.Clamp(line.GetPlayProgress(currentTimeMs), 0.0, 1.0);
                return textLeft + (textRight - textLeft) * progress;
            }

            double headX = textLeft;
            double originX = line.PrimaryPosition.X;
            var chars = line.PrimaryRenderChars;
            for (int i = 0; i < chars.Count; i++)
            {
                var ch = chars[i];
                double progress = ch.GetPlayProgress(currentTimeMs);
                double charLeft = originX + ch.LayoutRect.X;
                if (progress > 0 && progress < 1)
                    return Math.Clamp(charLeft + ch.LayoutRect.Width * progress, textLeft, textRight);
                if (progress >= 1)
                    headX = Math.Max(headX, charLeft + ch.LayoutRect.Width);
                else
                    break;
            }
            return Math.Clamp(headX, textLeft, textRight);
        }

        /// <summary>上报当前行实际绘制边界（元素坐标 DIP，主文本、发音和翻译合并）：
        /// 布局边界 + 布局内位置偏移，再补上垂直居中平移——OnCanvasDraw 绘制时才加
        /// offsetY（(画布高-块高)/2，见 OnCanvasDraw），此处用同样的公式补偿，
        /// 窗口据此把环境取色采样收窄到歌词实际所在的背景环带。</summary>
        private void ReportTextBounds(RenderLyricsLine line, double canvasWidth, double canvasHeight)
        {
            double rawOffsetY = (canvasHeight - line.BottomRightPosition.Y - _nextLineHeight) / 2;
            double offsetY = _taskbarMode && !_hasAuxiliaryTracks ? rawOffsetY : Math.Max(0, rawOffsetY);
            bool hasBounds = false;
            Rect bounds = default;
            if (line.PrimaryTextLayout is { } primary)
            {
                var b = primary.LayoutBounds;
                bounds = new Rect(b.X + line.PrimaryPosition.X, b.Y + line.PrimaryPosition.Y + offsetY, b.Width, b.Height);
                hasBounds = true;
            }
            if (line.PronunciationLayer.Reveal.Value > 0.001 && line.PronunciationLayer.Layout is { } pronunciation)
            {
                var b = pronunciation.LayoutBounds;
                var pronunciationBounds = new Rect(b.X + line.PronunciationLayer.Position.X,
                    b.Y + line.PronunciationLayer.Position.Y + offsetY, b.Width, b.Height);
                if (hasBounds) bounds.Union(pronunciationBounds);
                else bounds = pronunciationBounds;
                hasBounds = true;
            }
            if (line.TranslationLayer.Reveal.Value > 0.001 && line.TranslationLayer.Layout is { } secondary)
            {
                var b = secondary.LayoutBounds;
                var translation = new Rect(b.X + line.TranslationLayer.Position.X, b.Y + line.TranslationLayer.Position.Y + offsetY, b.Width, b.Height);
                if (hasBounds) bounds.Union(translation);
                else bounds = translation;
                hasBounds = true;
            }
            if (hasBounds && _taskbarMode)
            {
                double left = Math.Clamp(bounds.X, 0, canvasWidth);
                double top = Math.Clamp(bounds.Y, 0, canvasHeight);
                double right = Math.Clamp(bounds.Right, 0, canvasWidth);
                double bottom = Math.Clamp(bounds.Bottom, 0, canvasHeight);
                if (right > left + 1 && bottom > top + 1)
                    bounds = new Rect(left, top, right - left, bottom - top);
                else
                    hasBounds = false;
            }
            _lastTextBounds = hasBounds ? new TextBoundsBox(bounds) : null;
        }

        private void DisposeCurrentLine()
        {
            _taskbarPanX = 0;
            _hasAuxiliaryTracks = false;
            _nextLine?.Dispose();
            _nextLine = null;
            _nextLineHeight = 0;
            DisposeShadowResources();
            if (_currentLine is null) return;
            _currentLine.DisposeCaches();
            _currentLine.DisposeTextLayout();
            _currentLine.DisposeTextGeometry();
            _currentLine = null;
            _renderLineList.Clear();
            _lastTextBounds = null;   // 行已销毁（切行/无歌词/设备重建），窗口回退窗口环带采样
        }

        // ── 反相软阴影 ───────────────────────────────────────────────────────

        /// <summary>按当前行字形重建阴影剪影（渲染线程，仅行构建时调用）。主文本按字符
        /// 垂直分条（在字符布局矩形边界处裁开，相邻字符的光晕互不叠画），模糊后逐字符
        /// 以与填充一致的映射绘制，阴影跟随字浮/字缩；发音和翻译行无动效，各自一条剪影。</summary>
        private void RebuildShadowResources(ICanvasResourceCreator resourceCreator)
        {
            var line = _currentLine;
            if (line?.PrimaryTextLayout is null) return;
            if (_shadowStrength <= 0) return;   // 阴影关闭：不建剪影资源，绘制 pass 同样跳过

            _shadowBrush = new CanvasSolidColorBrush(resourceCreator, DesktopLyricsShadow.Invert(_color));

            if (line.PrimaryRenderChars is { } chars && chars.Count > 0)
            {
                _charSlices = [];
                Rect? previousClip = null;
                for (int i = 0; i < chars.Count; i++)
                {
                    var ch = chars[i];
                    var clip = ch.LayoutRect;
                    if (clip.Height <= 0) continue;

                    // 命中测试盒退化（宽度为 0）时借用相邻字符的盒子合成，否则该字符
                    // 剪影为空——只剩邻字光晕盖住其左半边，表现为最后一个字符阴影缺失
                    // （尾字符为标点时墨水恰好偏左，缺陷被掩盖）
                    if (clip.Width <= 0)
                    {
                        if (previousClip is { } prev)
                            clip = new Rect(prev.Right, clip.Y, prev.Width, clip.Height);
                        else if (chars.Count > 1 && chars[1].LayoutRect.Width > 0)
                            clip = new Rect(Math.Max(0, chars[1].LayoutRect.X - chars[1].LayoutRect.Width), clip.Y, chars[1].LayoutRect.Width, clip.Height);
                        else
                            continue;
                    }

                    // 首尾分条向外再扩一个字宽：外侧没有邻居，外扩不会与相邻分条叠画，
                    // 用来兜住边缘字形墨水出框被裁切
                    if (i == 0)
                        clip = clip.Extend(clip.Width, 0, 0, 0);
                    if (i == chars.Count - 1)
                        clip = clip.Extend(0, 0, Math.Max(clip.Width, 4), 0);

                    var list = new CanvasCommandList(resourceCreator);
                    // 分条即字符命中测试盒：水平按字符列精确裁开（相邻列互不重叠，光晕不二次叠画）；
                    // 盒高本身就是整行高（含字形上伸/下延），垂直不再外扩，避免换行歌词时
                    // 把相邻子行的字形裁进本条造成双重阴影
                    using (var clSession = list.CreateDrawingSession())
                    using (clSession.CreateLayer(1f, clip))
                    {
                        clSession.DrawTextLayout(line.PrimaryTextLayout, line.PrimaryPosition, _shadowBrush);
                    }
                    _charSlices.Add(new CharShadowSlice(ch, list, CreateShadowBlur(list)));
                    previousClip = clip;
                }
            }
            else
            {
                _primaryWholeShadowList = new CanvasCommandList(resourceCreator);
                using (var clSession = _primaryWholeShadowList.CreateDrawingSession())
                {
                    clSession.DrawTextLayout(line.PrimaryTextLayout, line.PrimaryPosition, _shadowBrush);
                }
                _primaryWholeShadowBlur = CreateShadowBlur(_primaryWholeShadowList);
            }

            if (line.PronunciationLayer.Layout is { } pronunciation)
            {
                _pronunciationShadowList = new CanvasCommandList(resourceCreator);
                using (var clSession = _pronunciationShadowList.CreateDrawingSession())
                {
                    clSession.DrawTextLayout(pronunciation, line.PronunciationLayer.Position, _shadowBrush);
                }
                _pronunciationShadowBlur = CreateShadowBlur(_pronunciationShadowList);
            }

            if (line.TranslationLayer.Layout is { } secondary)
            {
                _secondaryShadowList = new CanvasCommandList(resourceCreator);
                using (var clSession = _secondaryShadowList.CreateDrawingSession())
                {
                    clSession.DrawTextLayout(secondary, line.TranslationLayer.Position, _shadowBrush);
                }
                _secondaryShadowBlur = CreateShadowBlur(_secondaryShadowList);
            }
        }

        private GaussianBlurEffect CreateShadowBlur(CanvasCommandList source)
        {
            // Soft 边界让模糊在剪影边缘自然衰减，不产生命令列表边界的硬截断
            return new GaussianBlurEffect
            {
                Source = source,
                BlurAmount = DesktopLyricsShadow.BlurSigma,
                BorderMode = EffectBorderMode.Soft,
            };
        }

        /// <summary>画当前行的软阴影剪影（须在填充文字之前、与文字同一 offsetY 变换下调用）。
        /// 画笔颜色每帧同步为当前文字色的反相：换色逐帧生效，无需重建剪影。
        /// 强度 ≤1 单层绘制；>1 叠加第二遍（整体不透明度上限 1，超出部分靠二次叠加加深光晕）。</summary>
        private void DrawTextShadow(CanvasDrawContext ds)
        {
            if (_shadowStrength <= 0) return;   // 阴影关闭：直接跳过本绘制 pass
            var line = _currentLine;
            if (line is null || _shadowBrush is null) return;
            bool hasSlices = _charSlices is { } slices && slices.Count > 0;
            if (!hasSlices && _primaryWholeShadowBlur is null && _secondaryShadowBlur is null && _pronunciationShadowBlur is null) return;

            float baseAlpha = (float)Math.Min(1.0, _shadowStrength);
            float extraAlpha = (float)Math.Max(0.0, _shadowStrength - 1.0);
            // 与 TextBlock 渲染器同源公式：DesktopLyricsShadow.SplitStrength(_shadowStrength)
            // （此处内联避免每帧元组解构），0–50 单层，50–100 第二遍叠加

            for (int pass = 0; pass < 2; pass++)
            {
                float alpha = pass == 0 ? baseAlpha : extraAlpha;
                if (alpha <= 0) break;
                _shadowBrush.Color = DesktopLyricsShadow.Invert(_color, alpha);

                if (hasSlices)
                {
                    // 主文本逐字符切片：dest 映射与共享库 DrawSingleCharacter 完全一致
                    // （缩放绕字符矩形中心 + 纵向浮动），外扩取块高容纳模糊光晕（同 glow 做法）
                    foreach (var slice in _charSlices!)
                    {
                        var rect = slice.Char.LayoutRect;
                        var sourceRect = new Rect(
                            rect.X + line.PrimaryPosition.X,
                            rect.Y + line.PrimaryPosition.Y,
                            rect.Width, rect.Height);
                        var destRect = sourceRect
                            .Scale(slice.Char.ScaleTransition.Value)
                            .AddY(slice.Char.FloatTransition.Value);
                        ds.DrawImage(slice.Blur, destRect.Extend(destRect.Height), sourceRect.Extend(sourceRect.Height));
                    }
                }
                else if (_primaryWholeShadowBlur is { } whole)
                {
                    ds.DrawImage(whole);
                }

                if (line.TranslationLayer.Reveal.Value > 0.001 && _secondaryShadowBlur is { } secondaryBlur)
                    ds.DrawImage(secondaryBlur);
                if (line.PronunciationLayer.Reveal.Value > 0.001 && _pronunciationShadowBlur is { } pronunciationBlur)
                    ds.DrawImage(pronunciationBlur);
            }
        }

        private void DisposeShadowResources()
        {
            // 先效果后源再画笔；Win2D Dispose 幂等，设备丢失后重复释放安全
            if (_charSlices is { } slices)
            {
                foreach (var slice in slices)
                {
                    slice.Blur.Dispose();
                    slice.List.Dispose();
                }
            }
            _charSlices = null;
            _primaryWholeShadowBlur?.Dispose();
            _primaryWholeShadowBlur = null;
            _primaryWholeShadowList?.Dispose();
            _primaryWholeShadowList = null;
            _secondaryShadowBlur?.Dispose();
            _secondaryShadowBlur = null;
            _secondaryShadowList?.Dispose();
            _secondaryShadowList = null;
            _pronunciationShadowBlur?.Dispose();
            _pronunciationShadowBlur = null;
            _pronunciationShadowList?.Dispose();
            _pronunciationShadowList = null;
            _shadowBrush?.Dispose();
            _shadowBrush = null;
        }

        /// <summary>二分查找当前行（StartMs &lt;= t 的最后一行；间隙期保持上一行，与文本渲染器行为一致）。</summary>
        private int FindCurrentLineIndex(double effectiveMs)
        {
            var lyrics = _lyrics;
            if (lyrics is null || lyrics.Count == 0) return -1;

            int lo = 0, hi = lyrics.Count - 1;
            int matched = -1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >>> 1;
                if (lyrics[mid].StartMs <= effectiveMs)
                {
                    matched = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }
            return matched;
        }
    }
}
