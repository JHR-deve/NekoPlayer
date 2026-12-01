using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System;
using WinUIMusicPlayer.Model;

namespace WinUIMusicPlayer.View.Controls
{
    public sealed partial class SongGridCardControl : UserControl
    {
        public static readonly DependencyProperty MusicProperty =
            DependencyProperty.Register(nameof(Music), typeof(Music), typeof(SongGridCardControl), new PropertyMetadata(null));

        public Music? Music
        {
            get => (Music?)GetValue(MusicProperty);
            set => SetValue(MusicProperty, value);
        }

        public event EventHandler<Music>? PlayRequested;

        public SongGridCardControl()
        {
            InitializeComponent();
        }

        private void CardRoot_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            PlayOverlayButton.Opacity = 1;
        }

        private void CardRoot_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            PlayOverlayButton.Opacity = 0;
        }

        private void PlayOverlayButton_Click(object sender, RoutedEventArgs e)
        {
            if (Music is { } music)
            {
                PlayRequested?.Invoke(this, music);
            }
        }
    }
}
