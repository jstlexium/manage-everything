using System.Diagnostics;
using AppBureau.Apps;
using AppBureau.Audio;
using AppBureau.Display;
using AppBureau.Shell;
using AppBureau.Wallpaper;

namespace AppBureau.Profiles;

/// <summary>Ce qu'a donné l'application d'un profil : ce qui a été fait, et ce qui n'a pas pu l'être.</summary>
public sealed record ApplyReport(List<string> Done, List<string> Problems);

/// <summary>
/// Photographie l'état actuel du PC dans un profil, et applique un profil.
/// À appeler depuis le thread UI (le voile de luminosité y vit).
/// </summary>
public static class ProfileApplier
{
    // ======================= Photographie =======================

    /// <summary>Remplit le profil avec les réglages actuels (son, écrans, fond d'écran, alimentation).</summary>
    public static async Task CaptureAsync(Profile profile)
    {
        CaptureSound(profile.Sound);
        CaptureDisplay(profile.Display);
        await CaptureWallpaperAsync(profile.Wallpaper);

        var (plans, active) = await PowerPlans.ListAsync();
        var plan = plans.FirstOrDefault(p => p.Guid == active);
        profile.Power.PlanGuid = plan?.Guid;
        profile.Power.PlanName = plan?.Name;
        profile.Power.Include = plan is not null;
        profile.RefreshTexts();
    }

    private static void CaptureSound(SoundPart sound)
    {
        using var audio = new AudioService();
        var outputs = audio.GetOutputs();
        var defaultId = audio.GetDefaultOutputId();
        sound.OutputId = defaultId;
        sound.OutputName = outputs.FirstOrDefault(o => o.Id == defaultId)?.Name;

        using (var endpoint = audio.OpenDefaultOutput())
        {
            if (endpoint is not null)
            {
                sound.SetVolume = true;
                sound.Volume = Math.Round(endpoint.Volume * 100);
                sound.MuteMode = endpoint.IsMuted ? 2 : 1;
            }
        }

        sound.AppVolumes.Clear();
        foreach (var session in audio.RefreshSessions(outputs))
        {
            if (session.IsSystemSounds || NativeMethods.GetProcessPath(session.ProcessId) is not { } path)
                continue;
            var exe = Path.GetFileName(path);
            if (sound.AppVolumes.Any(a => string.Equals(a.Exe, exe, StringComparison.OrdinalIgnoreCase)))
                continue;
            sound.AppVolumes.Add(new AppVolume
            {
                Exe = exe,
                Name = ProcessScanner.DisplayName(path),
                Volume = Math.Round(session.Volume * 100),
                Muted = session.IsMuted,
            });
        }
        sound.Include = true;
    }

    private static void CaptureDisplay(DisplayPart display)
    {
        var service = new DisplayService();
        display.Monitors.Clear();
        display.RefreshRule = 0;
        display.HdrRule = 0;
        display.SetBrightness = false;

        foreach (var info in service.GetDisplays())
        {
            var mode = service.GetCurrentMode(info.GdiName);
            var hdr = service.GetHdr(info);
            var level = ScreenDimmer.GetLevel(info.GdiName);
            display.Monitors.Add(new MonitorSnapshot
            {
                Name = info.FriendlyName,
                GdiName = info.GdiName,
                Width = mode?.Width ?? 0,
                Height = mode?.Height ?? 0,
                Hz = mode?.RefreshRate ?? 0,
                HdrMode = hdr.Supported ? (hdr.Enabled ? 1 : 2) : 0,
                SetBrightness = true,
                Brightness = Math.Round(level * 100),
            });
        }
        display.Include = display.Monitors.Count > 0;
    }

    private static async Task CaptureWallpaperAsync(WallpaperPart wallpaper)
    {
        wallpaper.Slots.Clear();
        wallpaper.Playback = wallpaper.Audio = wallpaper.Icons = 0;
        if (WallpaperEngineService.FindExecutable() is not { } exe)
        {
            wallpaper.Include = false;
            return;
        }

        var (current, library) = await Task.Run(() => (WallpaperEngineService.ReadCurrent(exe), WallpaperEngineService.LoadLibrary(exe)));
        foreach (var (monitor, folder) in current.OrderBy(c => c.Key))
        {
            var info = library.FirstOrDefault(w => WallpaperEngineService.NormalizeFolder(w.Folder) == folder);
            wallpaper.Slots.Add(new WallpaperSlot
            {
                Monitor = monitor,
                ProjectJson = info?.ProjectJson ?? Path.Combine(folder, "project.json"),
                Title = info?.Title ?? Path.GetFileName(folder),
            });
        }
        wallpaper.Include = wallpaper.Slots.Count > 0;
    }

    // ======================= Application =======================

    public static async Task<ApplyReport> ApplyAsync(Profile profile)
    {
        var report = new ApplyReport([], []);

        await Try(report, "Alimentation", () => ApplyPowerAsync(profile.Power, report));
        await Try(report, "Applications", () => ApplyAppsAsync(profile.Apps, report));
        await Try(report, "Écran", () => { ApplyDisplay(profile.Display, report); return Task.CompletedTask; });
        await Try(report, "Son", () => { ApplySound(profile.Sound, report); return Task.CompletedTask; });
        await Try(report, "Fond d'écran", () => ApplyWallpaperAsync(profile.Wallpaper, report));
        return report;
    }

    private static async Task Try(ApplyReport report, string part, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            report.Problems.Add(Loc.F("{0} : {1}", Loc.T(part), ex.Message));
        }
    }

    private static async Task ApplyPowerAsync(PowerPart power, ApplyReport report)
    {
        if (!power.Include || power.PlanGuid is not { Length: > 0 } guid)
            return;

        var (plans, active) = await PowerPlans.ListAsync();
        var name = PowerPlans.LocalizedName(guid, power.PlanName);
        if (plans.All(p => p.Guid != guid.ToLowerInvariant()))
        {
            report.Problems.Add(Loc.F("Le mode d'alimentation « {0} » n'existe pas sur ce PC.", name));
            return;
        }
        if (active == guid.ToLowerInvariant())
            return;
        if (await PowerPlans.SetActiveAsync(guid))
            report.Done.Add(Loc.F("Alimentation : {0}", name));
        else
            report.Problems.Add(Loc.F("Windows a refusé le mode d'alimentation « {0} ».", name));
    }

    private static async Task ApplyAppsAsync(AppsPart apps, ApplyReport report)
    {
        if (!apps.Include || apps.Launch.Count + apps.Close.Count == 0)
            return;

        var running = await Task.Run(ProcessScanner.Scan);

        foreach (var entry in apps.Close)
        {
            var targets = running.Where(r => string.Equals(Path.GetFileName(r.ExePath), entry.Exe, StringComparison.OrdinalIgnoreCase)).ToList();
            if (targets.Count == 0)
                continue;
            foreach (var app in targets)
            {
                // Une fenêtre reçoit « fermer » (elle peut demander d'enregistrer) ; le reste est arrêté.
                if (app.Kind == AppKind.Window && ProcessScanner.RequestClose(app.Processes) > 0)
                    continue;
                ProcessScanner.Terminate(app.Processes);
            }
            report.Done.Add(Loc.F("Fermé : {0}", entry.Name));
        }

        foreach (var entry in apps.Launch)
        {
            if (running.Any(r => string.Equals(r.ExePath, entry.Path, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (!File.Exists(entry.Path))
            {
                report.Problems.Add(Loc.F("Introuvable : {0}", entry.Path));
                continue;
            }
            Process.Start(new ProcessStartInfo(entry.Path)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(entry.Path)!,
            })?.Dispose();
            report.Done.Add(Loc.F("Lancé : {0}", entry.Name));
        }
    }

    private static void ApplyDisplay(DisplayPart display, ApplyReport report)
    {
        if (!display.Include)
            return;

        var service = new DisplayService();
        var displays = service.GetDisplays();
        foreach (var info in displays)
        {
            var snapshot = Match(display.Monitors, info, displays);
            var current = service.GetCurrentMode(info.GdiName);

            // Mode : celui enregistré pour cet écran, sinon la règle « tous les écrans ».
            DisplayMode? target = null;
            if (snapshot is { Width: > 0 })
                target = new DisplayMode(snapshot.Width, snapshot.Height, snapshot.Hz);
            else if (display.RefreshRule != 0 && current is { } now)
            {
                var rates = service.GetModes(info.GdiName)
                    .Where(m => m.Width == now.Width && m.Height == now.Height)
                    .Select(m => m.RefreshRate).Distinct().ToList();
                if (rates.Count > 0)
                {
                    var hz = display.RefreshRule == 1
                        ? rates.Max()
                        : rates.OrderBy(r => Math.Abs(r - 60)).ThenByDescending(r => r).First();
                    target = now with { RefreshRate = hz };
                }
            }
            if (target is { } t && t != current)
            {
                if (service.SetMode(info.GdiName, t))
                    report.Done.Add(Loc.F("{0} : {1} × {2} à {3} Hz", info.FriendlyName, t.Width, t.Height, t.RefreshRate));
                else
                    report.Problems.Add(Loc.F("{0} : Windows a refusé {1} × {2} à {3} Hz.", info.FriendlyName, t.Width, t.Height, t.RefreshRate));
            }

            var hdrWanted = snapshot is { HdrMode: not 0 } ? snapshot.HdrMode : display.HdrRule;
            if (hdrWanted != 0)
            {
                var hdr = service.GetHdr(info);
                var on = hdrWanted == 1;
                if (hdr.Supported && hdr.Enabled != on)
                {
                    if (service.SetHdr(info, on))
                        report.Done.Add(Loc.F(on ? "{0} : HDR activé" : "{0} : HDR désactivé", info.FriendlyName));
                    else
                        report.Problems.Add(Loc.F("{0} : Windows a refusé de changer le HDR.", info.FriendlyName));
                }
            }

            double? level = snapshot is { SetBrightness: true } ? snapshot.Brightness
                : display.SetBrightness ? display.Brightness : null;
            if (level is { } l && Math.Abs(ScreenDimmer.GetLevel(info.GdiName) * 100 - l) > 0.5)
            {
                ScreenDimmer.SetLevel(info.GdiName, l / 100);
                report.Done.Add(Loc.F("{0} : luminosité {1} %", info.FriendlyName, Math.Round(l)));
            }
        }

        foreach (var missing in display.Monitors.Where(m => !IsConnected(m, displays)))
            report.Problems.Add(Loc.F("Écran non branché : {0}", missing.Name));
    }

    /// <summary>Retrouve l'écran : par son nom (EDID) s'il est unique, sinon par son nom GDI.</summary>
    private static MonitorSnapshot? Match(IEnumerable<MonitorSnapshot> snapshots, DisplayInfo? info, IReadOnlyList<DisplayInfo> displays) =>
        info is null ? null : snapshots.FirstOrDefault(s => Same(s, info, displays));

    private static bool Same(MonitorSnapshot s, DisplayInfo info, IReadOnlyList<DisplayInfo> displays)
    {
        var nameUnique = displays.Count(d => d.FriendlyName == info.FriendlyName) == 1;
        return nameUnique
            ? s.Name == info.FriendlyName
            : s.Name == info.FriendlyName && string.Equals(s.GdiName, info.GdiName, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsConnected(MonitorSnapshot s, IReadOnlyList<DisplayInfo> displays) => displays.Any(d => Same(s, d, displays));

    private static void ApplySound(SoundPart sound, ApplyReport report)
    {
        if (!sound.Include)
            return;

        using var audio = new AudioService();
        var outputs = audio.GetOutputs();

        if (sound.OutputId is { Length: > 0 } id)
        {
            var output = outputs.FirstOrDefault(o => o.Id == id)
                ?? outputs.FirstOrDefault(o => o.Name == sound.OutputName);
            if (output is null)
                report.Problems.Add(Loc.F("Sortie audio absente : {0}", sound.OutputName ?? id));
            else if (audio.GetDefaultOutputId() != output.Id)
            {
                audio.SetDefaultOutput(output.Id);
                report.Done.Add(Loc.F("Sortie audio : {0}", output.Name));
            }
        }

        using (var endpoint = audio.OpenDefaultOutput())
        {
            if (endpoint is not null)
            {
                if (sound.SetVolume)
                {
                    endpoint.Volume = (float)(sound.Volume / 100);
                    report.Done.Add(Loc.F("Volume général : {0} %", Math.Round(sound.Volume)));
                }
                if (sound.MuteMode != 0 && endpoint.IsMuted != (sound.MuteMode == 2))
                {
                    endpoint.IsMuted = sound.MuteMode == 2;
                    report.Done.Add(Loc.T(sound.MuteMode == 2 ? "Son coupé" : "Son rétabli"));
                }
            }
        }

        if (sound.AppVolumes.Count == 0)
            return;
        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var session in audio.RefreshSessions(outputs))
        {
            if (session.IsSystemSounds || NativeMethods.GetProcessPath(session.ProcessId) is not { } path)
                continue;
            var app = sound.AppVolumes.FirstOrDefault(a => string.Equals(a.Exe, Path.GetFileName(path), StringComparison.OrdinalIgnoreCase));
            if (app is null)
                continue;
            session.Volume = (float)(app.Volume / 100);
            session.IsMuted = app.Muted;
            changed.Add(app.Name);
        }
        if (changed.Count > 0)
            report.Done.Add(Loc.F("Volume des applications : {0}", string.Join(", ", changed)));
    }

    private static async Task ApplyWallpaperAsync(WallpaperPart wallpaper, ApplyReport report)
    {
        if (!wallpaper.Include || (wallpaper.Slots.Count == 0 && wallpaper.Playback + wallpaper.Audio + wallpaper.Icons == 0))
            return;
        if (WallpaperEngineService.FindExecutable() is not { } exe)
        {
            report.Problems.Add(Loc.T("Wallpaper Engine n'est pas installé."));
            return;
        }

        // Rien à afficher et Wallpaper Engine fermé : inutile de le lancer pour le mettre en pause.
        if (wallpaper.Slots.Count == 0 && !WallpaperEngineService.IsRunning())
            return;

        foreach (var slot in wallpaper.Slots)
        {
            if (!File.Exists(slot.ProjectJson))
            {
                report.Problems.Add(Loc.F("Fond d'écran introuvable : {0}", slot.Title));
                continue;
            }
            await WallpaperEngineService.SendAsync(exe, "openWallpaper", "-file", slot.ProjectJson, "-monitor", slot.Monitor.ToString());
            report.Done.Add(Loc.F("Fond d'écran {0} : {1}", slot.Monitor + 1, slot.Title));
        }

        var playback = wallpaper.Playback switch { 1 => "play", 2 => "pause", 3 => "stop", _ => null };
        if (playback is not null)
        {
            await WallpaperEngineService.SendAsync(exe, playback);
            report.Done.Add(Loc.T(wallpaper.Playback switch
            {
                1 => "Fond d'écran : lecture",
                2 => "Fond d'écran : en pause",
                _ => "Fond d'écran : arrêté",
            }));
        }
        if (wallpaper.Audio != 0)
        {
            await WallpaperEngineService.SendAsync(exe, wallpaper.Audio == 2 ? "mute" : "unmute");
            report.Done.Add(Loc.T(wallpaper.Audio == 2 ? "Fond d'écran : sans son" : "Fond d'écran : avec son"));
        }
        if (wallpaper.Icons != 0)
        {
            await WallpaperEngineService.SendAsync(exe, wallpaper.Icons == 2 ? "hideIcons" : "showIcons");
            report.Done.Add(Loc.T(wallpaper.Icons == 2 ? "Icônes du bureau masquées" : "Icônes du bureau affichées"));
        }
    }
}
