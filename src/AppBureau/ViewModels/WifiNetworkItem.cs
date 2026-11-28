using AppBureau.Network;

namespace AppBureau.ViewModels;

/// <summary>Une ligne de la liste Wi-Fi. Un clic l'ouvre : mot de passe et bouton de connexion.</summary>
public sealed class WifiNetworkItem : ObservableObject
{
    private readonly NetworkViewModel _owner;
    private bool _isConnected;
    private bool _isExpanded;
    private bool _isBusy;
    private string _password = "";
    private string _message = "";

    internal WifiNetworkItem(WifiNetworkInfo info, bool isConnected, NetworkViewModel owner)
    {
        Info = info;
        _isConnected = isConnected;
        _owner = owner;
    }

    internal WifiNetworkInfo Info { get; private set; }

    public string Ssid => Info.Ssid;

    // Segoe Fluent : barres de signal de 1 à 4.
    public string SignalGlyph => Info.Bars switch
    {
        <= 1 => "",
        2 => "",
        3 => "",
        _ => "",
    };

    public bool IsSecured => Info.IsSecured;
    public string Details => $"{(Info.IsSecured ? Loc.T("Sécurisé") : Loc.T("Ouvert"))} · {Info.Band} · {Info.Rssi} dBm";

    public bool IsConnected
    {
        get => _isConnected;
        set
        {
            if (SetProperty(ref _isConnected, value))
            {
                OnPropertyChanged(nameof(IsNotConnected));
                OnPropertyChanged(nameof(ShowPassword));
            }
        }
    }
    public bool IsNotConnected => !_isConnected;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value))
                OnPropertyChanged(nameof(ShowPassword));
        }
    }

    public bool ShowPassword => _isExpanded && !_isConnected && Info.IsSecured;

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (SetProperty(ref _isBusy, value))
                OnPropertyChanged(nameof(IsIdle));
        }
    }
    public bool IsIdle => !_isBusy;

    public string Password
    {
        get => _password;
        set => SetProperty(ref _password, value);
    }

    public string Message
    {
        get => _message;
        set
        {
            if (SetProperty(ref _message, value))
                OnPropertyChanged(nameof(HasMessage));
        }
    }
    public bool HasMessage => _message.Length > 0;

    internal void Update(WifiNetworkInfo info)
    {
        Info = info;
        OnPropertyChanged(nameof(SignalGlyph));
        OnPropertyChanged(nameof(Details));
    }

    public void Toggle() => IsExpanded = !IsExpanded;

    public void Connect() => _ = _owner.ConnectAsync(this);

    public void Disconnect() => _owner.Disconnect();
}
