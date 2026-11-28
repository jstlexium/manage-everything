namespace AppBureau.ViewModels;

/// <summary>Un réseau Wi-Fi déjà enregistré sur le PC : connexion en un clic, sans mot de passe.</summary>
public sealed class SavedNetworkItem : ObservableObject
{
    private readonly NetworkViewModel _owner;
    private bool _isConnected;
    private bool _isBusy;
    private string _message = "";

    internal SavedNetworkItem(string name, bool isConnected, NetworkViewModel owner)
    {
        Name = name;
        _isConnected = isConnected;
        _owner = owner;
    }

    public string Name { get; }

    public bool IsConnected
    {
        get => _isConnected;
        set
        {
            if (SetProperty(ref _isConnected, value))
                OnPropertyChanged(nameof(IsNotConnected));
        }
    }
    public bool IsNotConnected => !_isConnected;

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

    public void Connect() => _ = _owner.ConnectSavedAsync(this);

    public void Disconnect() => _owner.Disconnect();
}
