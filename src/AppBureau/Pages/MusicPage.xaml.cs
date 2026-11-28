using AppBureau.Music;
using AppBureau.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;

namespace AppBureau.Pages;

public sealed partial class MusicPage : Page
{
    public MusicPage()
    {
        ViewModel = new MusicViewModel();
        InitializeComponent();

        var start = MusicViewModel.StartTab;
        foreach (var item in Tabs.Items)
            item.IsSelected = item.Tag as string == start;
        ViewModel.Tab = start;

        // Spotify : la position et le volume ne s'envoient qu'au lâcher du curseur (pas à chaque pixel).
        SpotifySeekSlider.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => ViewModel.Spotify.Sp.IsSeeking = true), true);
        SpotifySeekSlider.AddHandler(PointerReleasedEvent, new PointerEventHandler((_, _) => ViewModel.Spotify.SpotifySeek(SpotifySeekSlider.Value)), true);
        SpotifySeekSlider.AddHandler(PointerCaptureLostEvent, new PointerEventHandler((_, _) =>
        {
            if (ViewModel.Spotify.Sp.IsSeeking) ViewModel.Spotify.SpotifySeek(SpotifySeekSlider.Value);
        }), true);
        SpotifyVolumeSlider.AddHandler(PointerReleasedEvent, new PointerEventHandler((_, _) => ViewModel.Spotify.SpotifySetVolume(SpotifyVolumeSlider.Value)), true);
        SpotifyVolumeSlider.AddHandler(PointerCaptureLostEvent, new PointerEventHandler((_, _) => ViewModel.Spotify.SpotifySetVolume(SpotifyVolumeSlider.Value)), true);

        Loaded += (_, _) => ViewModel.Start();
        // Quitter la page coupe ses horloges ; la musique, elle, continue.
        Unloaded += (_, _) => ViewModel.Dispose();
    }

    public MusicViewModel ViewModel { get; }

    private void Tabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem?.Tag is string tab)
            ViewModel.Tab = tab;
    }

    private static MusicTrack? TrackOf(object sender) => (sender as FrameworkElement)?.Tag as MusicTrack;

    // ---------------------------------------------------------------- lecteur intégré

    private void YtSearch_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        ViewModel.Query = args.QueryText;
        ViewModel.Search();
    }

    private void YtResult_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is MusicTrack track)
            ViewModel.Player.PlayNow(track);
    }

    private void Queue_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is MusicTrack track)
            ViewModel.Player.PlayAt(track);
    }

    private void PlayNext_Click(object sender, RoutedEventArgs e)
    {
        if (TrackOf(sender) is { } t) ViewModel.Player.PlayNext(t);
    }

    private void AddToQueue_Click(object sender, RoutedEventArgs e)
    {
        if (TrackOf(sender) is { } t) ViewModel.Player.AddToQueue(t);
    }

    private void RemoveFromQueue_Click(object sender, RoutedEventArgs e)
    {
        if (TrackOf(sender) is { } t) ViewModel.Player.RemoveFromQueue(t);
    }

    private void Download_Click(object sender, RoutedEventArgs e)
    {
        if (TrackOf(sender) is { } t) StartDownload(t);
    }

    private void DownloadCurrent_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Player.Track is { } t) StartDownload(t);
    }

    private void StartDownload(MusicTrack track)
    {
        if (!YtDlp.IsReady || track.Source != TrackSource.YouTube)
            return;
        ViewModel.Player.Download(track);
    }

    private void SettingsFlyout_Opening(object sender, object e)
    {
        ViewModel.RefreshCacheText();
        ViewModel.RefreshYtDlp();
    }

    private async void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(MusicSettings.Current.DownloadFolder);
        await Windows.System.Launcher.LaunchFolderPathAsync(MusicSettings.Current.DownloadFolder);
    }

    // ---------------------------------------------------------------- téléchargements

    private void LocalTrack_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is MusicTrack track)
            ViewModel.Player.PlayList(ViewModel.LocalTracks.ToList(), ViewModel.LocalTracks.IndexOf(track));
    }

    private void PlayAllLocal_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.LocalTracks.Count > 0)
            ViewModel.Player.PlayList(ViewModel.LocalTracks.ToList(), 0);
    }

    private async void RefreshLocal_Click(object sender, RoutedEventArgs e) => await ViewModel.ScanDownloadsAsync();

    // ---------------------------------------------------------------- Spotify

    private async void OpenSpotifyDashboard_Click(object sender, RoutedEventArgs e) =>
        await Windows.System.Launcher.LaunchUriAsync(new Uri("https://developer.spotify.com/dashboard"));

    private void CopyRedirect_Click(object sender, RoutedEventArgs e)
    {
        var data = new DataPackage();
        data.SetText(ViewModel.Spotify.RedirectUri);
        Clipboard.SetContent(data);
    }

    private void SpotifySearch_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        ViewModel.Spotify.SpotifyQuery = args.QueryText;
        ViewModel.Spotify.SearchSpotify();
    }

    private async void Liked_Click(object sender, RoutedEventArgs e) => await ViewModel.Spotify.ShowLikedAsync();

    private async void Playlist_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is SpotifyPlaylist playlist)
            await ViewModel.Spotify.ShowPlaylistAsync(playlist);
    }

    private void SpotifyTrack_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is MusicTrack track)
            ViewModel.Spotify.PlaySpotifyTrack(track);
    }

    private void SpotifyQueue_Click(object sender, RoutedEventArgs e)
    {
        if (TrackOf(sender) is { } t) ViewModel.Spotify.QueueSpotifyTrack(t);
    }

    private void PlayViaYouTube_Click(object sender, RoutedEventArgs e)
    {
        if (TrackOf(sender) is { } t)
        {
            ViewModel.Spotify.PlayViaYouTube(t);
            foreach (var item in Tabs.Items)
                item.IsSelected = item.Tag as string == "player";
        }
    }

    private async void DevicesFlyout_Opening(object sender, object e) => await ViewModel.Spotify.LoadDevicesAsync();

    private void Device_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is SpotifyDevice device)
        {
            ViewModel.Spotify.TransferTo(device);
            DevicesFlyout.Hide();
        }
    }

    private async void SpotifyQueueFlyout_Opening(object sender, object e) => await ViewModel.Spotify.LoadSpotifyQueueAsync();
}
