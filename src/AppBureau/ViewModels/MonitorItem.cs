using AppBureau.Display;

namespace AppBureau.ViewModels;

public sealed record ResolutionOption(int Width, int Height, bool IsNative)
{
    public string Label => IsNative ? Loc.F("{0} × {1}  (native)", Width, Height) : $"{Width} × {Height}";

    // Nom lu par les lecteurs d'écran.
    public override string ToString() => Label;
}

public sealed record RateOption(int Hz)
{
    public string Label => $"{Hz} Hz";
}

/// <summary>Un écran dans la page Écran : modes, HDR, luminosité et contraste.</summary>
public sealed class MonitorItem : ObservableObject, IDisposable
{
    private readonly DisplayInfo _info;
    private readonly DisplayService _service;
    private readonly DisplayViewModel _owner;
    private DdcMonitor? _ddc;
    private IReadOnlyList<DisplayMode> _modes = [];
    private DisplayMode? _current;
    private bool _syncing;
    private bool _isPrimary;

    private IReadOnlyList<ResolutionOption> _resolutions = [];
    private ResolutionOption? _selectedResolution;
    private IReadOnlyList<RateOption> _rates = [];
    private RateOption? _selectedRate;
    private bool _hdrSupported;
    private bool _hdrEnabled;
    private DdcState _ddcState = DdcState.Loading;
    private uint _brightnessMax = 100, _contrastMax = 100;
    private double _brightness, _contrast;
    private double _softBrightness = 100;

    private enum DdcState { Loading, Available, Unavailable }

    internal MonitorItem(DisplayInfo info, DisplayService service, DisplayViewModel owner)
    {
        _info = info;
        _service = service;
        _owner = owner;
        _isPrimary = info.IsPrimary;
        LoadModes();
        LoadOrientation();
        LoadScale();
        LoadHdr();
        LoadSoftBrightness();
        _ = LoadDdcAsync();
    }

    internal string GdiName => _info.GdiName;
    public string Name => _info.FriendlyName;
    public bool IsPrimary
    {
        get => _isPrimary;
        private set
        {
            if (SetProperty(ref _isPrimary, value))
            {
                OnPropertyChanged(nameof(CanSetPrimary));
                OnPropertyChanged(nameof(PrimaryStatus));
            }
        }
    }
    public string Summary => _current is { } m ? $"{m.Width} × {m.Height} · {m.RefreshRate} Hz" : "";

    /// <summary>Numéro affiché sur le schéma de disposition (1 = principal).</summary>
    public int Number { get; internal set; }
    public string NumberText => Number.ToString();

    /// <summary>Position et taille sur le bureau virtuel, relues à chaque appel.</summary>
    internal (int X, int Y, int Width, int Height)? Bounds => _service.GetBounds(_info.GdiName);

    // ---- Résolution et fréquence ----

    public IReadOnlyList<ResolutionOption> Resolutions
    {
        get => _resolutions;
        private set => SetProperty(ref _resolutions, value);
    }

    public ResolutionOption? SelectedResolution
    {
        get => _selectedResolution;
        set
        {
            if (!SetProperty(ref _selectedResolution, value) || _syncing || value is null || _current is not { } current)
                return;
            if (value.Width == current.Width && value.Height == current.Height)
                return;

            // Garder la fréquence actuelle si la nouvelle résolution la propose, sinon prendre la plus haute.
            var rates = RatesFor(value.Width, value.Height);
            var rate = rates.Contains(current.RefreshRate) ? current.RefreshRate : rates.Max();
            _ = _owner.ChangeModeAsync(this, new DisplayMode(value.Width, value.Height, rate));
        }
    }

    public IReadOnlyList<RateOption> RefreshRates
    {
        get => _rates;
        private set => SetProperty(ref _rates, value);
    }

    public RateOption? SelectedRate
    {
        get => _selectedRate;
        set
        {
            if (!SetProperty(ref _selectedRate, value) || _syncing || value is null || _current is not { } current)
                return;
            if (value.Hz == current.RefreshRate)
                return;
            _ = _owner.ChangeModeAsync(this, current with { RefreshRate = value.Hz });
        }
    }

    internal DisplayMode? CurrentMode => _current;

    /// <summary>Relit les modes depuis Windows et remet les listes en phase, sans rien appliquer.</summary>
    internal void LoadModes()
    {
        _modes = _service.GetModes(_info.GdiName);
        _current = _service.GetCurrentMode(_info.GdiName);

        // Un mode réglé ailleurs (panneau NVIDIA) peut être actif sans figurer dans la liste de Windows : on l'y ajoute,
        // sinon la liste et la fréquence restent vides.
        if (_current is { } active && !_modes.Contains(active))
            _modes = [.. _modes, active];

        _syncing = true;
        try
        {
            var native = _modes.OrderByDescending(m => m.Width * m.Height).FirstOrDefault();
            Resolutions = _modes
                .Select(m => (m.Width, m.Height)).Distinct()
                .OrderByDescending(r => r.Width * r.Height).ThenByDescending(r => r.Width)
                .Select(r => new ResolutionOption(r.Width, r.Height, r.Width == native.Width && r.Height == native.Height))
                .ToList();

            if (_current is { } current)
            {
                RefreshRates = RatesFor(current.Width, current.Height).Select(hz => new RateOption(hz)).ToList();
                SelectedResolution = Resolutions.FirstOrDefault(r => r.Width == current.Width && r.Height == current.Height);
                SelectedRate = RefreshRates.FirstOrDefault(r => r.Hz == current.RefreshRate);
            }
        }
        finally
        {
            _syncing = false;
        }
        OnPropertyChanged(nameof(Summary));
    }

    /// <summary>Changement fait hors de l'app (Paramètres Windows, panneau NVIDIA, jeu) : on se remet en phase.</summary>
    internal void RefreshFromWindows()
    {
        if (_service.GetCurrentMode(_info.GdiName) != _current)
            LoadModes();
        if (_service.GetOrientation(_info.GdiName) != _orientation)
            LoadOrientation();
        if (_service.GetScale(_info)?.Current is { } scale && _scaleSteps.ElementAtOrDefault(_scaleIndex) != scale)
            LoadScale();
    }

    /// <summary>Après un changement appliqué par l'app : tout relire, voile compris.</summary>
    internal void Reload(bool isPrimary)
    {
        IsPrimary = isPrimary;
        LoadModes();
        LoadOrientation();
        LoadScale();
        ReapplySoftBrightness();
    }

    // ---- Orientation ----

    private int _orientation;

    // Ordre = valeurs DMDO_* de Windows.
    public IReadOnlyList<string> Orientations { get; } = [Loc.T("Paysage"), Loc.T("Portrait"), Loc.T("Paysage (retourné)"), Loc.T("Portrait (retourné)")];

    public int SelectedOrientationIndex
    {
        get => _orientation;
        set
        {
            if (value < 0 || !SetProperty(ref _orientation, value) || _syncing)
                return;
            _ = _owner.ChangeOrientationAsync(this, value);
        }
    }

    private void LoadOrientation()
    {
        _syncing = true;
        try { SelectedOrientationIndex = _service.GetOrientation(_info.GdiName); }
        finally { _syncing = false; }
    }

    // ---- Échelle (taille du texte et des éléments) ----

    private IReadOnlyList<int> _scaleSteps = [];
    private IReadOnlyList<string> _scaleOptions = [];
    private int _scaleIndex = -1;

    public IReadOnlyList<string> ScaleOptions
    {
        get => _scaleOptions;
        private set => SetProperty(ref _scaleOptions, value);
    }

    public bool ScaleAvailable => _scaleSteps.Count > 0;

    public int SelectedScaleIndex
    {
        get => _scaleIndex;
        set
        {
            if (value < 0 || !SetProperty(ref _scaleIndex, value) || _syncing)
                return;
            // Comme dans Paramètres : appliqué tout de suite, sans confirmation.
            _service.SetScale(_info, _scaleSteps[value]);
        }
    }

    private void LoadScale()
    {
        if (_service.GetScale(_info) is not { } scale)
            return;
        _syncing = true;
        try
        {
            if (!scale.Steps.SequenceEqual(_scaleSteps))
            {
                _scaleSteps = scale.Steps;
                ScaleOptions = scale.Steps.Select(s => s == scale.Recommended ? Loc.F("{0} % (recommandé)", s) : Loc.F("{0} %", s)).ToList();
                OnPropertyChanged(nameof(ScaleAvailable));
            }
            SelectedScaleIndex = scale.Steps.ToList().IndexOf(scale.Current);
        }
        finally { _syncing = false; }
    }

    // ---- Écran principal ----

    public bool CanSetPrimary => !_isPrimary;

    public string PrimaryStatus => _isPrimary
        ? Loc.T("C'est l'écran principal.")
        : Loc.T("Barre des tâches et nouvelles fenêtres s'ouvrent sur l'écran principal.");

    public void MakePrimary() => _ = _owner.SetPrimaryAsync(this);

    private List<int> RatesFor(int width, int height) =>
        _modes.Where(m => m.Width == width && m.Height == height)
              .Select(m => m.RefreshRate).Distinct().OrderByDescending(hz => hz).ToList();

    // ---- HDR ----

    public bool HdrSupported
    {
        get => _hdrSupported;
        private set
        {
            if (SetProperty(ref _hdrSupported, value))
                OnPropertyChanged(nameof(HdrStatus));
        }
    }

    public bool HdrEnabled
    {
        get => _hdrEnabled;
        set
        {
            if (!SetProperty(ref _hdrEnabled, value) || _syncing)
                return;
            _service.SetHdr(_info, value);
            _ = ReloadHdrSoonAsync();
        }
    }

    public string HdrStatus => _hdrSupported ? Loc.T("Couleurs et luminosité étendues.") : Loc.T("Cet écran ne gère pas le HDR.");

    private void LoadHdr()
    {
        var (supported, enabled) = _service.GetHdr(_info);
        _syncing = true;
        try
        {
            HdrSupported = supported;
            HdrEnabled = enabled;
        }
        finally
        {
            _syncing = false;
        }
    }

    // Windows met un instant à basculer : on relit l'état réel ensuite.
    private async Task ReloadHdrSoonAsync()
    {
        await Task.Delay(800);
        LoadHdr();
    }

    // ---- Luminosité et contraste (DDC/CI) ----

    public bool IsDdcLoading => _ddcState == DdcState.Loading;
    public bool IsDdcAvailable => _ddcState == DdcState.Available;
    public bool IsDdcUnavailable => _ddcState == DdcState.Unavailable;

    public double Brightness
    {
        get => _brightness;
        set
        {
            value = Math.Round(Math.Clamp(value, 0, 100));
            if (!SetProperty(ref _brightness, value))
                return;
            OnPropertyChanged(nameof(BrightnessText));
            if (!_syncing)
                _ddc?.Write(DisplayNative.VcpBrightness, (uint)Math.Round(value * _brightnessMax / 100));
        }
    }

    public double Contrast
    {
        get => _contrast;
        set
        {
            value = Math.Round(Math.Clamp(value, 0, 100));
            if (!SetProperty(ref _contrast, value))
                return;
            OnPropertyChanged(nameof(ContrastText));
            if (!_syncing)
                _ddc?.Write(DisplayNative.VcpContrast, (uint)Math.Round(value * _contrastMax / 100));
        }
    }

    public string BrightnessText => ((int)_brightness).ToString();
    public string ContrastText => ((int)_contrast).ToString();

    private async Task LoadDdcAsync()
    {
        _ddc = _service.OpenDdc(_info);
        var brightness = _ddc is null ? null : await _ddc.ReadAsync(DisplayNative.VcpBrightness);
        var contrast = brightness is null || _ddc is null ? null : await _ddc.ReadAsync(DisplayNative.VcpContrast);

        _syncing = true;
        try
        {
            if (brightness is { } b)
            {
                _brightnessMax = b.Maximum;
                Brightness = 100.0 * b.Current / b.Maximum;
            }
            if (contrast is { } c)
            {
                _contrastMax = c.Maximum;
                Contrast = 100.0 * c.Current / c.Maximum;
            }
        }
        finally
        {
            _syncing = false;
        }

        _ddcState = brightness is null ? DdcState.Unavailable : DdcState.Available;
        OnPropertyChanged(nameof(IsDdcLoading));
        OnPropertyChanged(nameof(IsDdcAvailable));
        OnPropertyChanged(nameof(IsDdcUnavailable));
    }

    // ---- Luminosité logicielle (repli quand le DDC/CI ne répond pas) ----

    // Le voile vit au niveau de l'app (ScreenDimmer) : il reste posé quand on quitte la page.

    public double SoftBrightness
    {
        get => _softBrightness;
        set
        {
            value = Math.Round(Math.Clamp(value, 10, 100));
            if (!SetProperty(ref _softBrightness, value))
                return;
            OnPropertyChanged(nameof(SoftBrightnessText));
            ScreenDimmer.SetLevel(_info.GdiName, value / 100);
        }
    }

    public string SoftBrightnessText => ((int)_softBrightness).ToString();

    private void LoadSoftBrightness() =>
        _softBrightness = Math.Round(ScreenDimmer.GetLevel(_info.GdiName) * 100);

    /// <summary>Après un changement de résolution, le voile est recalé sur la nouvelle taille de l'écran.</summary>
    internal void ReapplySoftBrightness()
    {
        if (_softBrightness < 100)
            ScreenDimmer.SetLevel(_info.GdiName, _softBrightness / 100);
    }

    // Nom lu par les lecteurs d'écran (sinon : nom du type).
    public override string ToString() => Name;

    public void Dispose() => _ddc?.Dispose();
}
