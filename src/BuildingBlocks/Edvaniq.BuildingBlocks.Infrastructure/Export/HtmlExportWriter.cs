using System.Collections;
using System.Globalization;
using System.Net;
using System.Text;

namespace Edvaniq.BuildingBlocks.Infrastructure.Export;

// Shows text of users and of the AI, never write a value without Encode.
internal sealed class HtmlExportWriter : IExportWriter, IDisposable
{
    private readonly StreamWriter html;
    private int rows;

    public HtmlExportWriter(Stream output, ExportHeader header)
    {
        html = new StreamWriter(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        html.Write($$"""
            <!DOCTYPE html>
            <html lang="de">
            <head>
            <meta charset="utf-8">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'">
            <title>Datenexport {{Encode(header.Service)}}</title>
            <style>
            body { font-family: sans-serif; margin: 2rem; max-width: 60rem; }
            table { border-collapse: collapse; margin-bottom: 1rem; width: 100%; }
            th, td { border: 1px solid #999; padding: .3rem .6rem; text-align: left; vertical-align: top; }
            th { width: 14rem; }
            td { overflow-wrap: anywhere; white-space: pre-wrap; }
            </style>
            </head>
            <body>
            <h1>Datenexport</h1>
            <table>
            <tr><th>Dienst</th><td>{{Encode(header.Service)}}</td></tr>
            <tr><th>Zeitpunkt des Exports</th><td>{{Encode(TextOf(header.CreatedAt))}}</td></tr>
            <tr><th>Konto-ID</th><td>{{Encode(header.UserId)}}</td></tr>
            </table>

            """);
    }

    public void StartTable(ExportTable table)
    {
        rows = 0;
        html.WriteLine($"<h2>{Encode(table.Title)}</h2>");
    }

    public void Row(IEnumerable<ExportValue> values)
    {
        rows++;
        html.WriteLine("<table>");
        foreach (var (name, value, aiGenerated) in values)
        {
            // The same mark as on the pages of the web app
            var mark = aiGenerated ? " data-ai-generated=\"true\"" : "";
            html.WriteLine($"<tr><th>{Encode(JsonExportWriter.NameOf(name))}</th><td{mark}>{Encode(TextOf(value))}</td></tr>");
        }

        html.WriteLine("</table>");
    }

    public void EndTable()
    {
        if (rows == 0)
        {
            html.WriteLine("<p>Keine Einträge.</p>");
        }
    }

    public void Finish(IReadOnlyList<ExportFile> files)
    {
        if (files.Count > 0)
        {
            html.WriteLine("<h2>Hochgeladene Dateien im Original</h2>\n<ul>");
            foreach (var file in files)
            {
                html.WriteLine($"<li><a href=\"{ExportHeader.FilesDirectory}/{Encode(Uri.EscapeDataString(file.Name))}\">{Encode(file.Title)}</a></li>");
            }

            html.WriteLine("</ul>");
        }

        html.WriteLine("</body>\n</html>");
    }

    public void Dispose() => html.Dispose();

    private static string Encode(string text) => WebUtility.HtmlEncode(text);

    private static string TextOf(object? value) => value switch
    {
        null => "",
        string text => text,
        bool flag => flag ? "ja" : "nein",
        DateTime moment => moment.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture),
        DateOnly day => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        byte[] bytes => Convert.ToBase64String(bytes),
        IEnumerable list => string.Join('\n', list.Cast<object?>().Select(TextOf)),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
    };
}