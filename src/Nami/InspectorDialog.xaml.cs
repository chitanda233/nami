using Nami.Services;
using System.Collections.ObjectModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Nami.Mpv;
using Nami.Player;

namespace Nami;

public sealed class InspectorRow(string name, string value)
{
    public string Name { get; } = name;
    public string Value { get; set; } = value;
}

/// <summary>IINA's Inspector: what mpv knows about the current file, refreshed once a second.</summary>
public sealed partial class InspectorDialog : ContentDialog
{
    private readonly ObservableCollection<InspectorRow> _rows = [];
    private readonly DispatcherQueueTimer _timer;

    private static readonly (string label, string prop, bool osd)[] Props =
    [
        ("File", "path", false),
        ("Title", "media-title", false),
        ("Container", "file-format", false),
        ("Size", "file-size", true),
        ("Duration", "duration", true),
        ("Chapter count", "chapter-list/count", false),
        ("", "", false),
        ("Video codec", "video-codec", false),
        ("Resolution", "video-params/w", false),
        ("Display resolution", "video-params/dw", false),
        ("Pixel format", "video-params/pixelformat", false),
        ("Primaries / transfer", "video-params/primaries", false),
        ("Color matrix", "video-params/colormatrix", false),
        ("Frame rate", "container-fps", false),
        ("Measured frame rate", "estimated-vf-fps", false),
        ("Video bitrate", "video-bitrate", true),
        ("Hardware decoding", "hwdec-current", false),
        ("", "", false),
        ("Audio codec", "audio-codec", false),
        ("Sample rate", "audio-params/samplerate", false),
        ("Channels", "audio-params/channels", false),
        ("Audio format", "audio-params/format", false),
        ("Audio bitrate", "audio-bitrate", true),
        ("Output device", "audio-device", false),
        ("", "", false),
        ("Cache", "demuxer-cache-duration", true),
        ("Dropped frames", "frame-drop-count", false),
        ("A/V sync offset", "avsync", false),
    ];

    private readonly PlayerViewModel _vm;

    public InspectorDialog(PlayerViewModel vm)
    {
        _vm = vm;
        InitializeComponent();
        Rows.ItemsSource = _rows;
        Refresh();
        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    private void Refresh()
    {
        var p = _vm.Player;
        if (p is null) return;
        var values = new List<InspectorRow>();
        foreach (var (label, prop, osd) in Props)
        {
            if (prop.Length == 0) { values.Add(new InspectorRow("", "")); continue; }
            string? v = osd ? OsdString(p, prop) : p.GetString(prop);
            if (prop == "video-params/w")
            {
                string? h = p.GetString("video-params/h");
                v = v is null ? null : $"{v} × {h}";
            }
            else if (prop == "video-params/dw")
            {
                string? h = p.GetString("video-params/dh");
                string? a = p.GetString("video-params/aspect");
                v = v is null ? null : $"{v} × {h}" + (a is null ? "" : L.F("  (aspect {0:0.###})", double.Parse(a, System.Globalization.CultureInfo.InvariantCulture)));
            }
            else if (prop == "video-params/primaries")
            {
                string? g = p.GetString("video-params/gamma");
                v = v is null ? null : $"{v} / {g}";
            }
            if (string.IsNullOrEmpty(v)) continue;
            values.Add(new InspectorRow(L.T(label), v));
        }

        // metadata tags
        var meta = MetadataPairs(p);
        if (meta.Count > 0)
        {
            values.Add(new InspectorRow("", ""));
            values.AddRange(meta.Select(kv => new InspectorRow(kv.Key, kv.Value)));
        }

        // In-place update keeps the scroll position.
        for (int i = 0; i < values.Count; i++)
        {
            if (i < _rows.Count)
            {
                if (_rows[i].Name != values[i].Name) _rows[i] = values[i];
                else if (_rows[i].Value != values[i].Value) _rows[i] = values[i];
            }
            else _rows.Add(values[i]);
        }
        while (_rows.Count > values.Count) _rows.RemoveAt(_rows.Count - 1);
    }

    private static unsafe string? OsdString(MpvPlayer p, string prop)
    {
        byte* s = LibMpv.mpv_get_property_osd_string(p.Handle, prop);
        if (s == null) return null;
        try { return LibMpv.Utf8(s); }
        finally { LibMpv.mpv_free(s); }
    }

    private static List<KeyValuePair<string, string>> MetadataPairs(MpvPlayer p)
    {
        var list = new List<KeyValuePair<string, string>>();
        string? count = p.GetString("metadata/list/count");
        if (!int.TryParse(count, out int n)) return list;
        for (int i = 0; i < Math.Min(n, 40); i++)
        {
            string? k = p.GetString($"metadata/list/{i}/key");
            string? v = p.GetString($"metadata/list/{i}/value");
            if (!string.IsNullOrEmpty(k) && !string.IsNullOrEmpty(v)) list.Add(new(k, v.Length > 300 ? v[..300] + "…" : v));
        }
        return list;
    }
}
