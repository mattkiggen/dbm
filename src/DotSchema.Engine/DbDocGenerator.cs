using System.Net;
using System.Text;
using DotSchema.Core.Abstractions;
using DotSchema.Core.Model;
using DotSchema.Core.Snapshot;

namespace DotSchema.Engine;

/// <summary>
/// Generates Liquibase-compatible static HTML documentation (<c>db-doc</c>):
/// index, authors, changelogs, current tables, pending changesets/SQL, and recent changesets.
/// </summary>
public sealed class DbDocGenerator
{
    public DbDocResult Generate(
        string outputDirectory,
        DatabaseChangeLog changeLog,
        DatabaseSnapshot snapshot,
        IReadOnlyList<RanChangeSet> ranChangeSets,
        IReadOnlyList<ChangeSet> pendingChangeSets,
        string pendingSql)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        Directory.CreateDirectory(outputDirectory);
        var generated = new List<string>();

        var globalDir = Path.Combine(outputDirectory, "global");
        var authorsDir = Path.Combine(outputDirectory, "authors");
        var changeLogsDir = Path.Combine(outputDirectory, "changelogs");
        var tablesDir = Path.Combine(outputDirectory, "tables");
        var pendingDir = Path.Combine(outputDirectory, "pending");
        var recentDir = Path.Combine(outputDirectory, "recent");

        Directory.CreateDirectory(globalDir);
        Directory.CreateDirectory(authorsDir);
        Directory.CreateDirectory(changeLogsDir);
        Directory.CreateDirectory(tablesDir);
        Directory.CreateDirectory(pendingDir);
        Directory.CreateDirectory(recentDir);

        void WriteDoc(string relativePath, string content)
        {
            var fullPath = Path.Combine(outputDirectory, relativePath);
            var dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(fullPath, content, Encoding.UTF8);
            generated.Add(fullPath);
        }

        // Stylesheet
        WriteDoc(Path.Combine("global", "stylesheet.css"), BuildStylesheet());

        // Authors
        var authors = changeLog.ChangeSets
            .GroupBy(cs => cs.Author, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var authorsIndexBody = new StringBuilder();
        authorsIndexBody.AppendLine("<h1>Authors</h1><ul>");
        foreach (var group in authors)
        {
            var fileName = $"{SanitizeFileName(group.Key)}.html";
            authorsIndexBody.AppendLine($"<li><a href=\"{E(fileName)}\">{E(group.Key)}</a> ({group.Count()} changesets)</li>");

            var authorPage = new StringBuilder();
            authorPage.AppendLine($"<h1>Author: {E(group.Key)}</h1>");
            authorPage.AppendLine(RenderChangeSetTable(group.ToList(), ranChangeSets));
            WriteDoc(Path.Combine("authors", fileName), WrapHtml($"Author: {group.Key}", authorPage.ToString(), "../"));
        }

        authorsIndexBody.AppendLine("</ul>");
        WriteDoc(Path.Combine("authors", "index.html"), WrapHtml("Authors", authorsIndexBody.ToString(), "../"));

        // Changelogs
        var logs = changeLog.ChangeSets
            .GroupBy(cs => cs.EffectiveFilePath, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var logsIndexBody = new StringBuilder();
        logsIndexBody.AppendLine("<h1>ChangeLogs</h1><ul>");
        foreach (var group in logs)
        {
            var fileName = $"{SanitizeFileName(group.Key)}.html";
            logsIndexBody.AppendLine($"<li><a href=\"{E(fileName)}\">{E(group.Key)}</a> ({group.Count()} changesets)</li>");

            var logPage = new StringBuilder();
            logPage.AppendLine($"<h1>ChangeLog: {E(group.Key)}</h1>");
            logPage.AppendLine(RenderChangeSetTable(group.ToList(), ranChangeSets));
            WriteDoc(Path.Combine("changelogs", fileName), WrapHtml($"ChangeLog: {group.Key}", logPage.ToString(), "../"));
        }

        logsIndexBody.AppendLine("</ul>");
        WriteDoc(Path.Combine("changelogs", "index.html"), WrapHtml("ChangeLogs", logsIndexBody.ToString(), "../"));

        // Current Tables
        var tables = snapshot.Schemas
            .SelectMany(s => s.Tables.Select(t => (Schema: s.Name, Table: t)))
            .OrderBy(x => x.Schema, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Table.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var tablesIndexBody = new StringBuilder();
        tablesIndexBody.AppendLine("<h1>Current Tables</h1><ul>");
        foreach (var (schemaName, table) in tables)
        {
            var fileName = $"{SanitizeFileName(table.Name)}.html";
            tablesIndexBody.AppendLine($"<li><a href=\"{E(fileName)}\">{E(schemaName)}.{E(table.Name)}</a> ({table.Columns.Count} columns)</li>");

            var tablePage = new StringBuilder();
            tablePage.AppendLine($"<h1>Table: {E(schemaName)}.{E(table.Name)}</h1>");
            if (!string.IsNullOrWhiteSpace(table.Remarks))
            {
                tablePage.AppendLine($"<p>{E(table.Remarks)}</p>");
            }

            tablePage.AppendLine("<h2>Columns</h2><table><thead><tr><th>Name</th><th>Type</th><th>Nullable</th><th>Default</th><th>Remarks</th></tr></thead><tbody>");
            foreach (var col in table.Columns.OrderBy(c => c.OrdinalPosition))
            {
                tablePage.AppendLine(
                    $"<tr><td>{E(col.Name)}</td><td>{E(col.DataType)}</td><td>{(col.Nullable ? "YES" : "NO")}</td>" +
                    $"<td>{E(col.DefaultValue ?? string.Empty)}</td><td>{E(col.Remarks ?? string.Empty)}</td></tr>");
            }

            tablePage.AppendLine("</tbody></table>");

            if (table.PrimaryKey is not null)
            {
                tablePage.AppendLine($"<h2>Primary Key</h2><p>{E(table.PrimaryKey.Name ?? "PK")}: {E(string.Join(", ", table.PrimaryKey.ColumnNames))}</p>");
            }

            if (table.ForeignKeys.Count > 0)
            {
                tablePage.AppendLine("<h2>Foreign Keys</h2><ul>");
                foreach (var fk in table.ForeignKeys)
                {
                    tablePage.AppendLine($"<li>{E(fk.Name)}: ({E(string.Join(", ", fk.BaseColumnNames))}) &rarr; {E(fk.ReferencedTableName)}({E(string.Join(", ", fk.ReferencedColumnNames))})</li>");
                }

                tablePage.AppendLine("</ul>");
            }

            if (table.Indexes.Count > 0)
            {
                tablePage.AppendLine("<h2>Indexes</h2><ul>");
                foreach (var idx in table.Indexes)
                {
                    tablePage.AppendLine($"<li>{(idx.Unique ? "UNIQUE " : string.Empty)}{E(idx.Name)}: ({E(string.Join(", ", idx.ColumnNames))})</li>");
                }

                tablePage.AppendLine("</ul>");
            }

            WriteDoc(Path.Combine("tables", fileName), WrapHtml($"Table: {table.Name}", tablePage.ToString(), "../"));
        }

        tablesIndexBody.AppendLine("</ul>");
        WriteDoc(Path.Combine("tables", "index.html"), WrapHtml("Current Tables", tablesIndexBody.ToString(), "../"));

        // Pending Changesets & SQL
        var pendingBody = new StringBuilder();
        pendingBody.AppendLine($"<h1>Pending Changesets ({pendingChangeSets.Count})</h1>");
        pendingBody.AppendLine(RenderChangeSetTable(pendingChangeSets, ranChangeSets));
        WriteDoc(Path.Combine("pending", "changesets.html"), WrapHtml("Pending Changesets", pendingBody.ToString(), "../"));

        var pendingSqlBody = new StringBuilder();
        pendingSqlBody.AppendLine("<h1>Pending SQL</h1>");
        pendingSqlBody.AppendLine($"<pre>{E(pendingSql)}</pre>");
        WriteDoc(Path.Combine("pending", "sql.html"), WrapHtml("Pending SQL", pendingSqlBody.ToString(), "../"));

        // Recent Changesets
        var recentBody = new StringBuilder();
        recentBody.AppendLine("<h1>Recent Changesets</h1>");
        recentBody.AppendLine("<table><thead><tr><th>Order</th><th>ID</th><th>Author</th><th>File</th><th>Executed</th><th>Type</th><th>Tag</th><th>Deployment ID</th></tr></thead><tbody>");
        foreach (var ran in ranChangeSets.OrderByDescending(r => r.OrderExecuted).Take(50))
        {
            recentBody.AppendLine(
                $"<tr><td>{ran.OrderExecuted}</td><td>{E(ran.Id)}</td><td>{E(ran.Author)}</td><td>{E(ran.FileName)}</td>" +
                $"<td>{E(ran.DateExecuted.ToString("u"))}</td><td>{E(ran.ExecType.ToLiquibaseString())}</td>" +
                $"<td>{E(ran.Tag ?? string.Empty)}</td><td>{E(ran.DeploymentId ?? string.Empty)}</td></tr>");
        }

        recentBody.AppendLine("</tbody></table>");
        WriteDoc(Path.Combine("recent", "changesets.html"), WrapHtml("Recent Changesets", recentBody.ToString(), "../"));

        // Index page
        var indexBody = new StringBuilder();
        indexBody.AppendLine("<h1>DotSchema Database Documentation</h1>");
        indexBody.AppendLine($"<p>ChangeLog: <strong>{E(changeLog.FilePath)}</strong></p>");
        indexBody.AppendLine($"<p>Database: <strong>{E(snapshot.DatabaseProductName)} {E(snapshot.DatabaseProductVersion)} ({E(snapshot.DialectName)})</strong></p>");
        indexBody.AppendLine("<h2>Summary</h2>");
        indexBody.AppendLine("<ul>");
        indexBody.AppendLine($"<li><a href=\"tables/index.html\">Current Tables</a> ({tables.Count})</li>");
        indexBody.AppendLine($"<li><a href=\"authors/index.html\">Authors</a> ({authors.Count})</li>");
        indexBody.AppendLine($"<li><a href=\"changelogs/index.html\">ChangeLogs</a> ({logs.Count})</li>");
        indexBody.AppendLine($"<li><a href=\"pending/changesets.html\">Pending Changesets</a> ({pendingChangeSets.Count})</li>");
        indexBody.AppendLine("<li><a href=\"pending/sql.html\">Pending SQL</a></li>");
        indexBody.AppendLine($"<li><a href=\"recent/changesets.html\">Recent Executed Changesets</a> ({ranChangeSets.Count})</li>");
        indexBody.AppendLine("</ul>");
        WriteDoc("index.html", WrapHtml("DotSchema DBDoc", indexBody.ToString(), string.Empty));

        return new DbDocResult(outputDirectory, generated);
    }

    private static string RenderChangeSetTable(IReadOnlyList<ChangeSet> changeSets, IReadOnlyList<RanChangeSet> ranChangeSets)
    {
        var ranMap = ranChangeSets.ToDictionary(r => r.Key, StringComparer.OrdinalIgnoreCase);
        var sb = new StringBuilder();
        sb.AppendLine("<table><thead><tr><th>ID</th><th>Author</th><th>File</th><th>Description</th><th>Status</th><th>Contexts</th><th>Labels</th></tr></thead><tbody>");
        foreach (var cs in changeSets)
        {
            var status = ranMap.TryGetValue(cs.Key, out var ran)
                ? ran.ExecType.ToLiquibaseString()
                : "PENDING";
            var desc = ChangeLogHistoryService.BuildDescription(cs);
            sb.AppendLine(
                $"<tr><td>{E(cs.Id)}</td><td>{E(cs.Author)}</td><td>{E(cs.EffectiveFilePath)}</td>" +
                $"<td>{E(desc)}</td><td>{E(status)}</td><td>{E(cs.Context ?? string.Empty)}</td><td>{E(cs.Labels ?? string.Empty)}</td></tr>");
        }

        sb.AppendLine("</tbody></table>");
        return sb.ToString();
    }

    private static string WrapHtml(string title, string body, string rootPrefix) => $$"""
        <!DOCTYPE html>
        <html lang="en">
        <head>
          <meta charset="utf-8" />
          <title>{{E(title)}}</title>
          <link rel="stylesheet" href="{{rootPrefix}}global/stylesheet.css" />
        </head>
        <body>
          <nav class="sidebar">
            <div class="brand">DotSchema DBDoc</div>
            <a href="{{rootPrefix}}index.html">Overview</a>
            <a href="{{rootPrefix}}tables/index.html">Current Tables</a>
            <a href="{{rootPrefix}}authors/index.html">Authors</a>
            <a href="{{rootPrefix}}changelogs/index.html">ChangeLogs</a>
            <a href="{{rootPrefix}}pending/changesets.html">Pending Changesets</a>
            <a href="{{rootPrefix}}pending/sql.html">Pending SQL</a>
            <a href="{{rootPrefix}}recent/changesets.html">Recent Changesets</a>
          </nav>
          <main class="content">
            {{body}}
          </main>
        </body>
        </html>
        """;

    private static string BuildStylesheet() => """
        body { font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", sans-serif; margin: 0; display: flex; color: #1f2937; background: #f9fafb; }
        .sidebar { width: 220px; min-height: 100vh; background: #111827; color: #f9fafb; padding: 20px; box-sizing: border-box; }
        .sidebar .brand { font-size: 1.1rem; font-weight: 700; margin-bottom: 18px; }
        .sidebar a { display: block; color: #d1d5db; text-decoration: none; padding: 6px 0; }
        .sidebar a:hover { color: #ffffff; }
        .content { flex: 1; padding: 28px; overflow-x: auto; }
        table { border-collapse: collapse; width: 100%; background: #ffffff; margin-top: 12px; }
        th, td { border: 1px solid #e5e7eb; padding: 8px 10px; text-align: left; font-size: 0.92rem; }
        th { background: #f3f4f6; font-weight: 600; }
        pre { background: #111827; color: #e5e7eb; padding: 14px; border-radius: 6px; overflow-x: auto; }
        """;

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            if (ch == '/' || ch == '\\' || ch == ':' || invalid.Contains(ch))
            {
                sb.Append('_');
            }
            else
            {
                sb.Append(ch);
            }
        }

        return sb.Length == 0 ? "item" : sb.ToString();
    }

    private static string E(string value) => WebUtility.HtmlEncode(value);
}
