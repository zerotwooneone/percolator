// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Services;

using System.Collections.Generic;
using Percolator.Desktop.Common.Controls;

/// <summary>
/// Curated "Nerd / Dev" catalog section (F4). Nerd Font glyphs are private-use-area
/// codepoints rendered by the FiraCode Nerd Font Mono fallback family; keeping them
/// as hex codepoints (instead of literal characters) makes each mapping auditable.
/// Enum-backed entries reuse <see cref="NerdGlyph"/>, whose codepoints are already
/// verified against Assets/Fonts/FiraCodeNerdFontPropo-Regular.ttf. The remaining
/// codepoints follow the canonical Nerd Font mappings (fa-* in U+F000+, md-* in
/// U+F0001+, cod-* in U+EA60+) and are annotated for a font-cmap audit.
/// </summary>
internal static class NerdGlyphCatalogData
{
    internal const string CategoryName = "Nerd / Dev";

    internal static IReadOnlyList<EmojiCatalogEntry> Entries { get; } = Build();

    private static EmojiCatalogEntry FromGlyph(NerdGlyph glyph, string name, string[] shortcodes, params string[] keywords)
        => new(glyph.ToGlyphString(), name, shortcodes, keywords, CategoryName, true);

    private static EmojiCatalogEntry FromCodepoint(int codepoint, string name, string[] shortcodes, params string[] keywords)
        => new(char.ConvertFromUtf32(codepoint), name, shortcodes, keywords, CategoryName, true);

    private static IReadOnlyList<EmojiCatalogEntry> Build()
    {
        var entries = new List<EmojiCatalogEntry>
        {
            // --- NerdGlyph-enum-backed entries (codepoints verified against the bundled TTF). ---
            FromGlyph(NerdGlyph.Magnify, "search", ["nf-md-magnify"], "magnify", "find", "glass"),
            FromGlyph(NerdGlyph.Terminal, "terminal", ["nf-md-console"], "console", "cli", "shell", "prompt"),
            FromGlyph(NerdGlyph.Server, "server", ["nf-md-server"], "host", "relay", "backend"),
            FromGlyph(NerdGlyph.Database, "database", ["nf-md-database"], "db", "storage", "sql"),
            FromGlyph(NerdGlyph.Key, "key", ["nf-md-key"], "unlock", "password", "crypto"),
            FromGlyph(NerdGlyph.Shield, "shield", ["nf-md-shield"], "security", "protect"),
            FromGlyph(NerdGlyph.Lock, "lock", ["nf-md-lock"], "secure", "private", "locked"),
            FromGlyph(NerdGlyph.Unlock, "unlock", ["nf-md-lock_open"], "open", "unlocked"),
            FromGlyph(NerdGlyph.Check, "check", ["nf-md-check"], "done", "ok", "yes", "lgtm"),
            FromGlyph(NerdGlyph.CheckAll, "check all", ["nf-md-check_all"], "done", "read", "receipt"),
            FromGlyph(NerdGlyph.Circle, "circle", ["nf-md-checkbox_blank_circle"], "bullet", "status", "dot"),
            FromGlyph(NerdGlyph.Wifi, "wifi", ["nf-md-wifi"], "wireless", "signal", "online"),
            FromGlyph(NerdGlyph.WifiOff, "wifi off", ["nf-md-wifi_off"], "offline", "disconnected"),
            FromGlyph(NerdGlyph.RadioTower, "radio tower", ["nf-md-radio_tower"], "relay", "broadcast", "signal"),
            FromGlyph(NerdGlyph.RelayedRoute, "router wireless", ["nf-md-router_wireless"], "router", "relay", "route"),
            FromGlyph(NerdGlyph.DirectRoute, "resistor nodes", ["nf-md-resistor_nodes"], "route", "direct", "p2p", "mesh"),
            FromGlyph(NerdGlyph.MeshNetwork, "network wired", ["nf-fa-network_wired"], "network", "mesh", "lan"),
            FromGlyph(NerdGlyph.Swarm, "share nodes", ["nf-fa-share_nodes"], "swarm", "share", "nodes"),
            FromGlyph(NerdGlyph.TreeRouting, "graph outline", ["nf-md-graph_outline"], "graph", "tree", "routing", "topology"),
            FromGlyph(NerdGlyph.CloudLock, "cloud lock", ["nf-md-cloud_lock"], "cloud", "secure", "vault"),
            FromGlyph(NerdGlyph.Latency, "chart bar", ["nf-md-chart_bar"], "latency", "stats", "metrics", "graph"),
            FromGlyph(NerdGlyph.Inbox, "inbox", ["nf-md-inbox_outline"], "inbox", "messages", "mail"),
            FromGlyph(NerdGlyph.AddReaction, "add reaction", ["nf-md-sticker_plus_outline"], "sticker", "emoji", "react", "plus"),
            FromGlyph(NerdGlyph.ClockOutline, "clock", ["nf-md-clock_outline"], "time", "pending", "timer"),
            FromGlyph(NerdGlyph.AlertCircleOutline, "alert", ["nf-md-alert_circle_outline"], "error", "warning", "failed"),
            FromGlyph(NerdGlyph.ThemeLightDark, "theme", ["nf-md-theme_light_dark"], "dark", "light", "mode"),
            FromGlyph(NerdGlyph.AccountSwitch, "account switch", ["nf-md-account_switch"], "persona", "switch", "user"),
            FromGlyph(NerdGlyph.AccountEdit, "account edit", ["nf-md-account_edit"], "profile", "edit", "user"),
            FromGlyph(NerdGlyph.ShareVariant, "share", ["nf-md-share_variant"], "share", "send"),
            FromGlyph(NerdGlyph.Logout, "logout", ["nf-md-logout"], "exit", "sign out", "leave"),

            // --- fa-* additions (canonical FontAwesome 4 codepoints, Nerd Font preserved). ---
            FromCodepoint(0xF135, "rocket", ["nf-fa-rocket"], "launch", "ship", "space"),
            FromCodepoint(0xF188, "bug", ["nf-fa-bug"], "insect", "defect", "issue"),
            FromCodepoint(0xF06D, "fire", ["nf-fa-fire"], "hot", "lit", "flame"),
            FromCodepoint(0xF0F4, "coffee", ["nf-fa-coffee"], "java", "drink", "caffeine"),
            FromCodepoint(0xF121, "code", ["nf-fa-code"], "code", "brackets", "develop"),
            FromCodepoint(0xF0E7, "bolt", ["nf-fa-bolt"], "lightning", "fast", "zap"),
            FromCodepoint(0xF004, "heart", ["nf-fa-heart"], "love", "like"),
            FromCodepoint(0xF005, "star", ["nf-fa-star"], "favorite", "rate"),
            FromCodepoint(0xF024, "flag", ["nf-fa-flag"], "mark", "report"),
            FromCodepoint(0xF001, "music", ["nf-fa-music"], "audio", "song"),
            FromCodepoint(0xF030, "camera", ["nf-fa-camera"], "photo", "picture"),
            FromCodepoint(0xF02D, "book", ["nf-fa-book"], "docs", "read"),
            FromCodepoint(0xF0AD, "wrench", ["nf-fa-wrench"], "tool", "fix", "settings"),
            FromCodepoint(0xF091, "trophy", ["nf-fa-trophy"], "win", "award"),
            FromCodepoint(0xF06B, "gift", ["nf-fa-gift"], "present", "reward"),
            FromCodepoint(0xF072, "plane", ["nf-fa-plane"], "flight", "travel"),
            FromCodepoint(0xF1B9, "car", ["nf-fa-car"], "drive", "vehicle"),
            FromCodepoint(0xF21A, "ship", ["nf-fa-ship"], "boat", "sail"),
            FromCodepoint(0xF11B, "gamepad", ["nf-fa-gamepad"], "game", "controller"),
            FromCodepoint(0xF0F3, "bell", ["nf-fa-bell"], "notify", "alert"),
            FromCodepoint(0xF0AC, "globe", ["nf-fa-globe"], "world", "earth", "web"),
            FromCodepoint(0xF0C1, "link", ["nf-fa-link"], "url", "chain", "hyperlink"),
            FromCodepoint(0xF015, "home", ["nf-fa-home"], "house", "main"),
            FromCodepoint(0xF007, "user", ["nf-fa-user"], "person", "account"),
            FromCodepoint(0xF0C0, "users", ["nf-fa-users"], "group", "team", "people"),
            FromCodepoint(0xF120, "terminal", ["nf-fa-terminal"], "cli", "prompt", "shell"),
            FromCodepoint(0xF109, "laptop", ["nf-fa-laptop"], "computer", "code"),
            FromCodepoint(0xF12E, "puzzle piece", ["nf-fa-puzzle_piece"], "plugin", "extension"),
            FromCodepoint(0xF0EB, "lightbulb", ["nf-fa-lightbulb_o"], "idea", "tip", "hint"),
            FromCodepoint(0xF0C3, "flask", ["nf-fa-flask"], "science", "experiment", "test"),
            FromCodepoint(0xF0D0, "magic", ["nf-fa-magic"], "wand", "sparkle"),
            FromCodepoint(0xF0E9, "umbrella", ["nf-fa-umbrella"], "rain", "cover"),
            FromCodepoint(0xF13D, "anchor", ["nf-fa-anchor"], "sea", "dock", "moor"),
            FromCodepoint(0xF09B, "github", ["nf-fa-github"], "repo", "git", "octocat"),
            FromCodepoint(0xF1D3, "git", ["nf-fa-git"], "vcs", "source control", "merge"),
            FromCodepoint(0xF2DB, "microchip", ["nf-fa-microchip"], "chip", "cpu", "hardware"),
            FromCodepoint(0xF17C, "linux", ["nf-fa-linux"], "penguin", "tux", "os"),
            FromCodepoint(0xF179, "apple", ["nf-fa-apple"], "mac", "macos", "os"),
            FromCodepoint(0xF17A, "windows", ["nf-fa-windows"], "win", "os"),
            FromCodepoint(0xF17B, "android", ["nf-fa-android"], "os", "mobile"),
            FromCodepoint(0xF19D, "graduation cap", ["nf-fa-graduation_cap"], "learn", "student", "school"),
            FromCodepoint(0xF1E2, "bomb", ["nf-fa-bomb"], "explode", "boom"),
            FromCodepoint(0xF206, "bicycle", ["nf-fa-bicycle"], "bike", "cycle"),
            FromCodepoint(0xF06C, "leaf", ["nf-fa-leaf"], "green", "nature", "eco"),
            FromCodepoint(0xF2DC, "snowflake", ["nf-fa-snowflake_o"], "cold", "winter", "ice"),
            FromCodepoint(0xF1B8, "recycle", ["nf-fa-recycle"], "green", "reuse"),
            FromCodepoint(0xF1E5, "binoculars", ["nf-fa-binoculars"], "watch", "find", "search"),
            FromCodepoint(0xF1D8, "paper plane", ["nf-fa-paper_plane"], "send", "fly"),
            FromCodepoint(0xF11C, "keyboard", ["nf-fa-keyboard_o"], "type", "input", "keys"),
            FromCodepoint(0xF197, "space shuttle", ["nf-fa-space_shuttle"], "launch", "rocket", "nasa"),
            FromCodepoint(0xF240, "battery full", ["nf-fa-battery_full"], "charge", "power"),
            FromCodepoint(0xF0F5, "cutlery", ["nf-fa-cutlery"], "food", "eat", "fork"),
            FromCodepoint(0xF0FC, "beer", ["nf-fa-beer"], "drink", "cheers"),
            FromCodepoint(0xF164, "thumbs up", ["nf-fa-thumbs_up"], "like", "approve", "lgtm"),
            FromCodepoint(0xF087, "thumbs up outline", ["nf-fa-thumbs_o_up"], "approve", "ok"),
            FromCodepoint(0xF041, "map marker", ["nf-fa-map_marker"], "pin", "location", "place"),
            FromCodepoint(0xF0FB, "fighter jet", ["nf-fa-fighter_jet"], "jet", "fast", "plane"),
            FromCodepoint(0xF1B2, "cube", ["nf-fa-cube"], "box", "package"),
            FromCodepoint(0xF1B3, "cubes", ["nf-fa-cubes"], "stack", "blocks"),
            FromCodepoint(0xF00C, "check", ["nf-fa-check"], "ok", "done", "yes"),
            FromCodepoint(0xF00D, "times", ["nf-fa-times"], "close", "x", "no"),
            FromCodepoint(0xF071, "exclamation triangle", ["nf-fa-exclamation_triangle"], "warning", "caution"),
            FromCodepoint(0xF05A, "info circle", ["nf-fa-info_circle"], "info", "about"),
            FromCodepoint(0xF059, "question circle", ["nf-fa-question_circle"], "help", "faq"),
            FromCodepoint(0xF08B, "sign out", ["nf-fa-sign_out"], "exit", "logout"),
            FromCodepoint(0xF0E0, "envelope", ["nf-fa-envelope"], "mail", "message"),
            FromCodepoint(0xF0C2, "cloud", ["nf-fa-cloud"], "sky", "sync"),
            FromCodepoint(0xF06E, "eye", ["nf-fa-eye"], "view", "watch", "see"),
            FromCodepoint(0xF254, "hourglass", ["nf-fa-hourglass"], "wait", "time", "loading"),
            FromCodepoint(0xF0A1, "bullhorn", ["nf-fa-bullhorn"], "announce", "megaphone"),

            // --- md-* additions (canonical Material Design codepoints in the Nerd Font md range). ---
            FromCodepoint(0xF1029, "rocket", ["nf-md-rocket"], "launch", "ship", "fast"),
            FromCodepoint(0xF00E4, "bug", ["nf-md-bug"], "defect", "issue", "insect"),
            FromCodepoint(0xF0238, "fire", ["nf-md-fire"], "hot", "lit", "flame"),
            FromCodepoint(0xF0791, "check decagram", ["nf-md-check_decagram"], "verified", "badge", "approved"),
            FromCodepoint(0xF0868, "docker", ["nf-md-docker"], "container", "whale"),
            FromCodepoint(0xF0320, "python", ["nf-md-language_python"], "language", "snake", "py"),
            FromCodepoint(0xF031E, "javascript", ["nf-md-language_javascript"], "js", "language", "web"),
            FromCodepoint(0xF031B, "csharp", ["nf-md-language_csharp"], "dotnet", "c#", "language"),
            FromCodepoint(0xF06E5, "typescript", ["nf-md-language_typescript"], "ts", "language", "web"),
            FromCodepoint(0xF05C0, "xml", ["nf-md-xml"], "markup", "code", "html"),
            FromCodepoint(0xF06A9, "robot", ["nf-md-robot"], "bot", "machine", "android"),
            FromCodepoint(0xF02A0, "ghost", ["nf-md-ghost"], "spooky", "boo", "snap"),
            FromCodepoint(0xF0513, "thumb up", ["nf-md-thumb_up"], "like", "approve"),

            // --- cod-* additions (canonical Codicons range). ---
            FromCodepoint(0xEA79, "beaker", ["nf-cod-beaker"], "science", "test", "lab", "experiment"),
        };

        return entries;
    }
}
