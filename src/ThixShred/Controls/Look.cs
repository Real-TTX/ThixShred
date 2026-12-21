using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixShred.Core.Models;

namespace ThixShred.Controls;

/// <summary>Small pieces several pages share: a state with its icon and word, a disk with its serial number.</summary>
internal static class Look
{
    public static TextBlock Muted(string text, double size = MatTokens.Type.FsSm, bool wrap = true)
    {
        var block = new TextBlock { Text = text }.Themed("MatText.Muted");
        block.TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        block.TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis;
        block.FontSize = size;
        block.FontWeight = FontWeight.Normal; // also in a chosen row
        return block;
    }

    public static TextBlock Strong(string text, double size = MatTokens.Type.FsMd) =>
        new() { Text = text, FontWeight = FontWeight.SemiBold, FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };

    public static StackPanel Line(double spacing, params Control[] children)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing };
        line.Children.AddRange(children);
        return line;
    }

    /// <summary>A state: never the colour alone, always the icon and the word.</summary>
    public static Control State(string icon, string colour, string text, string? tip = null)
    {
        var words = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }.Use(TextBlock.ForegroundProperty, colour);
        ToolTip.SetTip(words, tip ?? text);
        Grid.SetColumn(words, 1);
        return new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { new MatIcon { Icon = icon, Size = 15, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, colour), words },
        };
    }

    public static Control State(WipeState state)
    {
        var (icon, colour) = Texts.StateLook(state);
        return State(icon, colour, Texts.State(state));
    }

    /// <summary>A line and a smaller one below it (the number and the slot of a disk, its size and kind); the tooltip explains them.</summary>
    public static Control DiskNumber(string number, string slot, string hint)
    {
        var cell = new StackPanel { Spacing = 1, Children = { new TextBlock { Text = number, TextTrimming = TextTrimming.CharacterEllipsis } } };
        if (slot.Length > 0)
        {
            cell.Children.Add(Muted(slot, MatTokens.Type.FsXs, wrap: false));
        }

        ToolTip.SetTip(cell, hint.Length > 0 ? hint : null);
        return cell;
    }

    /// <summary>A disk with its serial number; the icon is faint for one that cannot be chosen.</summary>
    public static Control DiskName(string model, string serial, bool isStrong = true)
    {
        var icon = new MatIcon { Icon = "hard-drive", Size = 15, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, isStrong ? "Mat.AccentText" : "Mat.TextFaint");
        var name = Strong(Texts.Name(model));
        ToolTip.SetTip(name, model);
        Grid.SetColumn(name, 1);
        var first = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8, Children = { icon, name } };
        return new StackPanel { Spacing = 2, Children = { first, Muted(serial.Length > 0 ? serial : T("Ohne Seriennummer", "No serial number"), MatTokens.Type.FsXs, wrap: false) } };
    }
}
