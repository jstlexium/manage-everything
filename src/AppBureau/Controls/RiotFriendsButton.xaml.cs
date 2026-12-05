using AppBureau.Games;
using AppBureau.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace AppBureau.Controls;

/// <summary>Un ami dans la liste du chat.</summary>
public sealed class FriendRow(RiotFriend f)
{
    public RiotFriend Friend { get; } = f;
    public string Name => Friend.Name;
    public string Tag => Friend.Tag.Length > 0 ? " #" + Friend.Tag : "";
    public string Status => Friend.Status;
    public double Opacity => Friend.IsOnline ? 1 : 0.5;
    public Brush Dot => Friend.State switch
    {
        "chat" => CareerFormat.Win,
        "away" or "dnd" => new SolidColorBrush(Microsoft.UI.Colors.Orange),
        _ => CareerFormat.Draw,
    };
    public override string ToString() => Name;
}

/// <summary>Un message affiché.</summary>
public sealed class MessageRow(RiotMessage m)
{
    public string Author => m.Author;
    public string Body => m.Body;
    public string Time => m.Time == DateTimeOffset.MinValue ? "" : m.Time.ToLocalTime().ToString("t", Loc.Culture);
    public Brush AuthorBrush => m.IsMine ? new SolidColorBrush(Microsoft.UI.Colors.Gold) : CareerFormat.Win;
}

/// <summary>
/// Bouton « amis » de Valorant : nombre d'amis en ligne ; le menu liste les amis (en ligne d'abord) et ouvre un chat privé.
/// Lu à travers le Riot Client de ce PC, actualisé toutes les 8 s tant que le menu est ouvert (1 min sinon).
/// </summary>
public sealed partial class RiotFriendsButton : UserControl
{
    private readonly DispatcherQueueTimer _timer;
    private RiotFriend? _chat;
    private string? _me;
    private bool _busy;

    public RiotFriendsButton()
    {
        InitializeComponent();
        _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.Interval = TimeSpan.FromMinutes(1);
        _timer.Tick += (_, _) => _ = LoadAsync();
        Loaded += (_, _) => { _timer.Start(); _ = LoadAsync(); };
        Unloaded += (_, _) => _timer.Stop();
    }

    private void Flyout_Opened(object? sender, object e)
    {
        _timer.Interval = TimeSpan.FromSeconds(8);
        _ = LoadAsync();
    }

    private void Flyout_Closed(object? sender, object e) => _timer.Interval = TimeSpan.FromMinutes(1);

    private async Task LoadAsync()
    {
        if (_busy)
            return;
        _busy = true;
        try
        {
            _me ??= await RiotFriendsService.MyPuuidAsync(CancellationToken.None);
            var friends = await RiotFriendsService.FriendsAsync(CancellationToken.None);
            CountText.Text = friends.Count(f => f.IsOnline).ToString(Loc.Culture);
            if (FriendsFlyout.IsOpen)
            {
                var selected = (FriendList.SelectedItem as FriendRow)?.Friend.Puuid;
                var rows = friends.Select(f => new FriendRow(f)).ToList();
                // Même liste : pas de redessin (garde la sélection et le défilement).
                if (FriendList.ItemsSource is not List<FriendRow> old || !old.Select(r => r.Friend).SequenceEqual(friends))
                {
                    FriendList.ItemsSource = rows;
                    FriendList.SelectedItem = rows.FirstOrDefault(r => r.Friend.Puuid == selected);
                }
                if (_chat is not null)
                    await LoadMessagesAsync();
            }
        }
        catch (ValorantException ex)
        {
            CountText.Text = "—";
            if (FriendsFlyout.IsOpen)
                ChatTitle.Text = ex.Message;
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException)
        {
            CountText.Text = "—";
        }
        finally
        {
            _busy = false;
        }
    }

    private async void FriendList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FriendList.SelectedItem is not FriendRow row || row.Friend.Puuid == _chat?.Puuid)
            return;
        _chat = row.Friend;
        ChatTitle.Text = $"{row.Name}{row.Tag} · {row.Status}";
        MessageBox.IsEnabled = SendButton.IsEnabled = true;
        MessageList.ItemsSource = null;
        await LoadMessagesAsync();
    }

    private async Task LoadMessagesAsync()
    {
        if (_chat is not { } friend)
            return;
        try
        {
            var messages = await RiotFriendsService.MessagesAsync(friend.Pid, _me ?? "", CancellationToken.None);
            if (_chat != friend)
                return;
            var count = (MessageList.ItemsSource as List<MessageRow>)?.Count ?? -1;
            if (count == messages.Count)
                return;
            var rows = messages.Select(m => new MessageRow(m)).ToList();
            MessageList.ItemsSource = rows;
            if (rows.Count > 0)
                MessageList.ScrollIntoView(rows[^1]);
        }
        catch (Exception ex) when (ex is ValorantException or HttpRequestException or System.Text.Json.JsonException)
        {
            ChatTitle.Text = ex.Message;
        }
    }

    private void MessageBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            e.Handled = true;
            Send_Click(sender, e);
        }
    }

    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        var text = MessageBox.Text.Trim();
        if (_chat is not { } friend || text.Length == 0)
            return;
        SendButton.IsEnabled = false;
        try
        {
            await RiotFriendsService.SendAsync(friend.Pid, text, CancellationToken.None);
            MessageBox.Text = "";
            await LoadMessagesAsync();
        }
        catch (ValorantException ex)
        {
            ChatTitle.Text = ex.Message;
        }
        finally
        {
            SendButton.IsEnabled = true;
        }
    }
}
