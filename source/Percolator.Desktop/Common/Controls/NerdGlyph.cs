namespace Percolator.Desktop.Common.Controls;

/// <summary>
/// Strongly-typed Nerd Font glyph definitions for P2P mesh network, routing, security, and telemetry iconography.
/// </summary>
// Codepoints verified against Assets/Fonts/FiraCodeNerdFontMono-Regular.ttf cmap
// (glyph names annotated per member — audit is a comment diff, not a font parse).
public enum NerdGlyph
{
    None = 0,
    DirectRoute = 0xF0B45,      // md-resistor_nodes
    RelayedRoute = 0xF0469,     // md-router_wireless
    MeshNetwork = 0xEF09,       // fa-network_wired
    Latency = 0xF0128,          // md-chart_bar
    TreeRouting = 0xF104A,      // md-graph_outline
    CloudLock = 0xF11F1,        // md-cloud_lock
    Swarm = 0xF1E0,             // fa-share_nodes
    Key = 0xF0306,              // md-key
    Shield = 0xF0498,           // md-shield
    Lock = 0xF033E,             // md-lock
    Unlock = 0xF033F,           // md-lock_open
    Check = 0xF012C,            // md-check
    CheckAll = 0xF012D,         // md-check_all
    Circle = 0xF012F,           // md-checkbox_blank_circle
    Server = 0xF048B,           // md-server
    Database = 0xF01BC,         // md-database
    Terminal = 0xF018D,         // md-console
    RadioTower = 0xF043B,       // md-radio_tower
    Wifi = 0xF05A9,             // md-wifi
    WifiOff = 0xF05AA,          // md-wifi_off
    Inbox = 0xF1274,            // md-inbox_outline
    AddReaction = 0xF136D,      // md-sticker_plus_outline
    ClockOutline = 0xF0150,     // md-clock_outline
    AlertCircleOutline = 0xF05D6, // md-alert_circle_outline
    ThemeLightDark = 0xF050E,   // md-theme_light_dark
    AccountSwitch = 0xF0019,    // md-account_switch
    AccountEdit = 0xF06BC,      // md-account_edit
    Account = 0xF0004,          // md-account
    AccountGroup = 0xF0009,     // md-account_group
    FormatListBulleted = 0xF0279, // md-format_list_bulleted
    Pin = 0xF0403,              // md-pin
    ShareVariant = 0xF0497,     // md-share_variant
    Logout = 0xF0343,           // md-logout
    Magnify = 0xF0349           // md-magnify
}

public static class NerdGlyphExtensions
{
    public static string ToGlyphString(this NerdGlyph glyph)
    {
        return glyph == NerdGlyph.None ? string.Empty : char.ConvertFromUtf32((int)glyph);
    }
}
