using System.Runtime.InteropServices;

namespace AppBureau.ViewModels;

/// <summary>
/// Un curseur de volume relié à Windows : volume 0–100, sourdine et vu-mètre.
/// Les écritures partent vers Windows tout de suite ; Sync() relit Windows pour
/// suivre les changements faits ailleurs (mélangeur Windows, touches du clavier…).
/// </summary>
public abstract class VolumeChannel : ObservableObject
{
    // Retombée du vu-mètre par image (~30 i/s) : monte d'un coup, redescend en douceur.
    private const double PeakDecay = 0.86;

    private double _volume;
    private bool _isMuted;
    private double _peak;

    public double Volume
    {
        get => _volume;
        set
        {
            value = Math.Round(Math.Clamp(value, 0, 100));
            if (!SetProperty(ref _volume, value))
                return;
            OnPropertyChanged(nameof(VolumeText));
            Try(() => WriteVolume((float)(value / 100)));
        }
    }

    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            if (!SetProperty(ref _isMuted, value))
                return;
            OnPropertyChanged(nameof(MuteGlyph));
            Try(() => WriteMute(value));
        }
    }

    public double Peak
    {
        get => _peak;
        private set => SetProperty(ref _peak, value);
    }

    public string VolumeText => ((int)_volume).ToString();

    public string MuteGlyph => _isMuted ? "" : "";

    public void ToggleMute() => IsMuted = !IsMuted;

    /// <summary>Relit volume et sourdine depuis Windows, sans les réécrire.</summary>
    public void Sync()
    {
        Try(() =>
        {
            var volume = Math.Round(ReadVolume() * 100);
            if (volume != _volume)
            {
                _volume = volume;
                OnPropertyChanged(nameof(Volume));
                OnPropertyChanged(nameof(VolumeText));
            }

            var muted = ReadMute();
            if (muted != _isMuted)
            {
                _isMuted = muted;
                OnPropertyChanged(nameof(IsMuted));
                OnPropertyChanged(nameof(MuteGlyph));
            }
        });
    }

    /// <summary>Avance le vu-mètre d'une image.</summary>
    public void TickPeak()
    {
        double target = 0;
        if (!_isMuted)
            Try(() => target = ReadPeak());

        var next = target >= _peak ? target : Math.Max(target, _peak * PeakDecay);
        Peak = next < 0.005 ? 0 : next;
    }

    protected abstract float ReadVolume();
    protected abstract void WriteVolume(float value);
    protected abstract bool ReadMute();
    protected abstract void WriteMute(bool value);
    protected abstract float ReadPeak();

    // Une sortie ou une app peut disparaître à tout moment : on ignore l'appel raté,
    // le prochain rafraîchissement retire l'élément.
    private static void Try(Action action)
    {
        try { action(); }
        catch (COMException) { }
        catch (InvalidComObjectException) { }
    }
}
