namespace Percolator.Desktop.Common.Controls;

/// <summary>
/// Strongly-typed Nerd Font glyph definitions for P2P mesh network, routing, security, and telemetry iconography.
/// </summary>
// Codepoints verified against Assets/Fonts/FiraCodeNerdFontPropo-Regular.ttf cmap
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
    AccountGroup = 0xF0849,     // md-account_group
    Crown = 0xF011D,            // md-crown
    AccountMultiplePlus = 0xF0800, // md-account_multiple_plus
    PackageVariant = 0xF03D7,   // md-package_variant
    Sprout = 0xF0E5F,           // md-sprout
    FolderOpen = 0xF0770,       // md-folder_open
    Eye = 0xF0208,              // md-eye
    Play = 0xF040A,             // md-play
    Pause = 0xF03E4,            // md-pause
    Handshake = 0xF1218,        // md-handshake
    EmoticonOutline = 0xF01F2,  // md-emoticon_outline
    Plus = 0xF0415,             // md-plus
    Attachment = 0xF0064,       // md-attachment
    BellOff = 0xF00E8,          // md-bell_off
    Broom = 0xF00E2,            // md-broom
    Close = 0xF0156,            // md-close
    ChevronDown = 0xF0140,      // md-chevron_down
    ArrowUp = 0xF0045,          // md-arrow_up
    ArrowDown = 0xF004D,        // md-arrow_down
    Reply = 0xF003A,            // md-reply
    DotsHorizontal = 0xF01D8,   // md-dots_horizontal
    Cog = 0xF0493,              // md-cog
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
