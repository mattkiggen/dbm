using DotSchema.Core.Abstractions;
using DotSchema.Core.Exceptions;
using DotSchema.Core.Model;
using DotSchema.Parsers.Common;
using DotSchema.Parsers.Yaml;

namespace DotSchema.Parsers.Formats;

public sealed class FlowFileParser : IFlowFileParser
{
    public FlowFile Parse(string content, string? filePath = null)
    {
        var root = AotYamlParser.Parse(content, filePath);
        if (root.Kind != StructuredNodeKind.Object)
        {
            throw new ChangeLogParseException("Flow file must be a YAML mapping.", filePath, root.LineNumber > 0 ? root.LineNumber : null);
        }

        var globalArgs = ReadStringMap(root.GetProperty("globalArgs"));
        var stages = new List<FlowStage>();

        var stagesNode = root.GetProperty("stages");
        if (stagesNode is not null)
        {
            if (stagesNode.Kind == StructuredNodeKind.Object && stagesNode.Properties is not null)
            {
                foreach (var kvp in stagesNode.Properties)
                {
                    stages.Add(ParseStage(kvp.Key, kvp.Value, filePath));
                }
            }
            else if (stagesNode.Kind == StructuredNodeKind.Array && stagesNode.Items is not null)
            {
                foreach (var item in stagesNode.Items)
                {
                    if (item.Kind == StructuredNodeKind.Object && item.Properties is not null)
                    {
                        foreach (var kvp in item.Properties)
                        {
                            stages.Add(ParseStage(kvp.Key, kvp.Value, filePath));
                        }
                    }
                }
            }
        }

        FlowStage? endStage = null;
        var endStageNode = root.GetProperty("endStage");
        if (endStageNode is not null && endStageNode.Kind != StructuredNodeKind.Null)
        {
            endStage = ParseStage("endStage", endStageNode, filePath);
        }

        return new FlowFile
        {
            FilePath = filePath,
            GlobalArgs = globalArgs,
            Stages = stages,
            EndStage = endStage
        };
    }

    private static FlowStage ParseStage(string name, StructuredNode node, string? filePath)
    {
        var actions = new List<FlowAction>();
        var actionsNode = node.GetProperty("actions");
        if (actionsNode is not null && actionsNode.Kind == StructuredNodeKind.Array && actionsNode.Items is not null)
        {
            foreach (var actionNode in actionsNode.Items)
            {
                actions.Add(ParseAction(actionNode, filePath));
            }
        }

        return new FlowStage
        {
            Name = name,
            Actions = actions
        };
    }

    private static FlowAction ParseAction(StructuredNode node, string? filePath)
    {
        var type = node.GetString("type")
            ?? throw new ChangeLogParseException("Flow action is missing required 'type' field.", filePath, node.LineNumber > 0 ? node.LineNumber : null);

        return new FlowAction
        {
            Type = type,
            Command = node.GetString("command") ?? node.GetString("cmd"),
            CmdArgs = ReadStringMap(node.GetProperty("cmdArgs")),
            GlobalArgs = ReadStringMap(node.GetProperty("globalArgs")),
            IfCondition = node.GetString("if") ?? node.GetString("ifCondition")
        };
    }

    private static Dictionary<string, string> ReadStringMap(StructuredNode? node)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (node is null || node.Kind != StructuredNodeKind.Object || node.Properties is null)
        {
            return map;
        }

        foreach (var kvp in node.Properties)
        {
            map[kvp.Key] = kvp.Value.AsString() ?? string.Empty;
        }

        return map;
    }
}
