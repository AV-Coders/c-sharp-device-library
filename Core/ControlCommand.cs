namespace AVCoders.Core;

public sealed record ControlCommand(string Action, string Target = "")
{
    public override string ToString() => Target == "" ? Action : $"{Action} {Target}";
}
