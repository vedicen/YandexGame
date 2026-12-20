using Godot;
using System;
using System.Globalization;
using System.Linq;

public partial class GameConsole
{
    private Player CommandTarget(string name, bool edit)
    {
        if (edit && !Multiplayer.IsServer())
        {
            Write(Tr("ATTR_HOST_ONLY"));
            return null;
        }
        if (name.Equals("me", StringComparison.OrdinalIgnoreCase)) return _player;
        foreach (Node node in GetTree().GetNodesInGroup("players"))
            if (node is Player player && string.Equals(player.DisplayName, name, StringComparison.OrdinalIgnoreCase))
                return player;
        Write(L10n.Format("PLAYER_UNKNOWN", name));
        return null;
    }

    private static string DescribeStat(AttributesComponent attributes, Stat stat) =>
        $"{stat}: {attributes.GetValue(stat):0.##}";

    private void HandleAttribute(string[] args)
    {
        if (args.Length < 2) { Write(Tr("HELP_ATTRIBUTE")); return; }
        var target = CommandTarget(args[1], args[0] is "add" or "remove");
        if (target == null) return;
        var attributes = target.Attributes;
        if (args is ["list", _])
        {
            Write(string.Join("\n", Enum.GetValues<Stat>().Select(s => DescribeStat(attributes, s))));
            return;
        }
        if (args.Length < 3 || !Enum.TryParse<Stat>(args[2].Equals("speed", StringComparison.OrdinalIgnoreCase)
            ? "MoveSpeed" : args[2], true, out var stat) || !Enum.IsDefined(stat))
        {
            Write(Tr("HELP_ATTRIBUTE"));
            return;
        }
        if (args is ["add", _, _, var amount])
        {
            var op = amount.EndsWith('%') ? ModifierOperation.Percent :
                amount.StartsWith('*') ? ModifierOperation.Multiply : ModifierOperation.Flat;
            string number = op switch
            {
                ModifierOperation.Percent => amount[..^1],
                ModifierOperation.Multiply => amount[1..],
                _ => amount
            };
            if (!float.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
                || !float.IsFinite(value) || Math.Abs(value) > 10000 || op == ModifierOperation.Multiply && value < 0)
            {
                Write(Tr("HELP_ATTRIBUTE"));
                return;
            }
            attributes.SetModifier("command", stat, op, value);
        }
        else if (args is ["remove", _, _]) attributes.RemoveModifier("command", stat);
        else if (args is not ["get", _, _]) { Write(Tr("HELP_ATTRIBUTE")); return; }
        Write(DescribeStat(attributes, stat));
    }

    private void HandleEffect(string[] args)
    {
        if (args.Length < 2) { Write(Tr("HELP_EFFECT")); return; }
        var target = CommandTarget(args[1], args[0] is "give" or "clear");
        if (target == null) return;
        var effects = target.StatusEffects;
        if (args is ["give", _, _, ..] && args.Length <= 4)
        {
            double duration = 0;
            string id = args[2].ToLowerInvariant();
            string path = $"res://inventory/effects/{id}.tres";
            if (!id.IsValidIdentifier() || !ResourceLoader.Exists(path) ||
                args.Length == 4 && (!double.TryParse(args[3], NumberStyles.Float, CultureInfo.InvariantCulture,
                    out duration) || duration <= 0 || duration > 86400) ||
                !effects.Apply(GD.Load<StatusEffect>(path), duration))
            {
                Write(Tr("HELP_EFFECT"));
                return;
            }
        }
        else if (args is ["clear", _]) effects.Clear();
        else if (args is ["clear", _, var id]) effects.Clear(id.ToLowerInvariant());
        else if (args is not ["list", _]) { Write(Tr("HELP_EFFECT")); return; }
        var active = effects.Describe();
        Write(active.Length == 0 ? Tr("NO_EFFECTS") : string.Join("\n", active));
    }
}
