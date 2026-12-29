using Dbm.Core.Checksum;

namespace Dbm.Core.Model;

public sealed record ModifySqlRule
{
    public ModifySqlMode Mode { get; init; }
    public string? Value { get; init; }
    public string? Replace { get; init; }
    public string? With { get; init; }
    public string? Dbms { get; init; }
    public string? Context { get; init; }
    public string? Labels { get; init; }
    public bool ApplyToRollback { get; init; }

    public void WriteCanonical(CanonicalWriter writer)
    {
        var visitorName = Mode switch
        {
            ModifySqlMode.Prepend => "prepend",
            ModifySqlMode.Append => "append",
            ModifySqlMode.Replace => "replace",
            ModifySqlMode.RegExpReplace => "regExpReplace",
            _ => "modifySql"
        };
        writer.BeginObject(visitorName);
        writer.FieldAlways("applyToRollback", ApplyToRollback);
        writer.Field("replace", Replace);
        writer.Field("value", Value);
        writer.Field("with", With);
        writer.EndObject();
    }
}
