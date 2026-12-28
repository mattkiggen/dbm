using DotSchema.Core.Checksum;

namespace DotSchema.Core.Model;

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
        writer.BeginObject("modifySql");
        writer.Field("mode", Mode.ToString());
        writer.Field("value", Value);
        writer.Field("replace", Replace);
        writer.Field("with", With);
        writer.Field("dbms", Dbms);
        writer.Field("context", Context);
        writer.Field("labels", Labels);
        writer.Field("applyToRollback", ApplyToRollback);
        writer.EndObject();
    }
}
