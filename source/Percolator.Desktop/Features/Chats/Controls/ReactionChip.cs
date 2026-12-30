// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/CodeBehind.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Controls;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;

/// <summary>
/// Emoji reaction chip rendered under a <see cref="ChatMessageBubble"/> (F1).
/// A <see cref="Button"/> subclass so it keeps the Fluent button chrome and
/// accessibility contract; <see cref="IsReacted"/> drives the <c>:reacted</c>
/// pseudo-class that the theme maps to accent tint + accent border (Slice A1 —
/// chip click toggles the local user's reaction via the bound command).
/// </summary>
[PseudoClasses(ReactedPseudoClass)]
public class ReactionChip : Button
{
    public const string ReactedPseudoClass = ":reacted";

    /// <summary>True when the local user has already reacted to this emoji group.</summary>
    public static readonly StyledProperty<bool> IsReactedProperty =
        AvaloniaProperty.Register<ReactionChip, bool>(nameof(IsReacted));

    static ReactionChip()
    {
        IsReactedProperty.Changed.AddClassHandler<ReactionChip>((chip, _) => chip.UpdateReactedPseudoClass());
    }

    public bool IsReacted
    {
        get => GetValue(IsReactedProperty);
        set => SetValue(IsReactedProperty, value);
    }

    /// <summary>
    /// Keep the <see cref="Button"/> style key so the chip inherits the Fluent
    /// <c>Button</c> ControlTheme (a bare subclass would render untemplated).
    /// </summary>
    protected override Type StyleKeyOverride => typeof(Button);

    private void UpdateReactedPseudoClass()
    {
        PseudoClasses.Set(ReactedPseudoClass, IsReacted);
    }
}
