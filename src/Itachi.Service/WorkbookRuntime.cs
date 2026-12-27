using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using Itachi.Core;
using Itachi.Core.Guardian;
using Itachi.Hands;

namespace Itachi.Service;

// Capability adapter for the installed artifact runtime. No guide names or owner phrases select it.
internal static class WorkbookRuntime
{
    internal const string Package = "@oai/artifact-tool";
    internal sealed record Cell(string Address, string? Text = null, double? Number = null, string? Formula = null);
    const string Builder = """
        import { Workbook, SpreadsheetFile } from '@oai/artifact-tool';
        let input = '';
        process.stdin.setEncoding('utf8');
        for await (const chunk of process.stdin) input += chunk;
        const {cells, sheet, path} = JSON.parse(input);
        const book = Workbook.create();
        const tab = book.worksheets.add(sheet);
        for (const cell of cells.filter(c => !c.formula)) {
            const value = cell.number ?? cell.text;
            tab.getRange(cell.address).values = [[typeof value === 'string' && value.startsWith('=') ? "'" + value : value]];
        }
        for (const cell of cells.filter(c => c.formula))
            tab.getRange(cell.address).formulas = [[cell.formula]];
        const result = await SpreadsheetFile.exportXlsx(book);
        await result.save(path);
        """;

    internal static bool Valid(Cell cell)
    {
        if (string.IsNullOrEmpty(cell.Address) || cell.Address.Length > 10) return false;
        int column = 0, i = 0;
        foreach (var ch in cell.Address.ToUpperInvariant())
        {
            if (!char.IsAsciiLetter(ch)) break;
            if (++i > 3) return false;
            column = column * 26 + ch - 'A' + 1;
        }
        return column is > 0 and <= 16384 && i < cell.Address.Length && cell.Address[i] != '0'
            && cell.Address[i..].All(char.IsAsciiDigit) && int.TryParse(cell.Address[i..], out var row) && row is > 0 and <= 1048576
            && (cell.Text != null ? 1 : 0) + (cell.Number != null ? 1 : 0) + (cell.Formula != null ? 1 : 0) == 1
            && (cell.Formula == null || HandsService.LocalFormula(cell.Formula));
    }

    static async Task<Dictionary<string, string>> Build(string path, string sheet, Cell[] cells, CancellationToken c)
    {
        if (cells.Any(x => x == null || !Valid(x)) ||
            cells.Select(x => x.Address).Distinct(StringComparer.OrdinalIgnoreCase).Count() != cells.Length ||
            string.IsNullOrWhiteSpace(sheet) || sheet.Length > 31 || sheet.IndexOfAny(['[', ']', ':', '/', '\\', '?', '*']) >= 0)
            throw new ArgumentException("Revisa el nombre, las referencias y las fórmulas de las celdas.");
        var res = await SkillRuntime.Invoke(SkillRuntime.BundledNode, ["--input-type=module", "-e", Builder],
            Path.Combine(SkillRuntime.Dependencies, "node"), c, Json.Write(new { path, sheet, cells }));
        if (res.Exit != 0 || !File.Exists(path)) throw new IOException("Falló la exportación del libro.");
        using var zip = ZipFile.OpenRead(path);
        using var stream = zip.GetEntry("xl/worksheets/sheet1.xml")?.Open() ?? throw new InvalidDataException();
        var content = XDocument.Load(stream);
        var ns = content.Root!.Name.Namespace;
        var written = content.Descendants(ns + "c").ToDictionary(x => (string)x.Attribute("r")!, StringComparer.OrdinalIgnoreCase);
        if (cells.Length == 0 && written.Values.Any(x => x.Elements().Any()))
            throw new InvalidDataException("La hoja creada contiene datos no solicitados.");
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cell in cells)
        {
            if (!written.TryGetValue(cell.Address, out var item) || item.Attribute("t")?.Value == "e")
                throw new InvalidDataException("No se confirmó la celda " + cell.Address);
            if (cell.Formula == null) continue;
            var value = item.Element(ns + "v")?.Value;
            if (item.Element(ns + "f") == null || value == null) throw new InvalidDataException("Falta la fórmula calculada.");
            values[cell.Address] = value;
        }
        return values;
    }

    internal static async Task<bool> Probe(CancellationToken c)
    {
        if (!File.Exists(SkillRuntime.BundledNode)) return false;
        var dir = Directory.CreateTempSubdirectory("jarvis-book-");
        var file = Path.Combine(dir.FullName, "probe.xlsx");
        try
        {
            var x = Random.Shared.Next(1, 100);
            var y = Random.Shared.Next(1, 100);
            var values = await Build(file, "QA", [new("A1", Number: x), new("A2", Number: y),
                new("A3", Formula: "=SUM(A1:A2)")], c);
            return int.TryParse(values["A3"], out var saved) && saved == x + y;
        }
        finally
        {
            File.Delete(file + ".inspect.ndjson");
            File.Delete(file);
            dir.Delete();
        }
    }

    internal static async Task<Outcome> Export(string root, string sheet, Cell[] cells, CancellationToken c)
    {
        Directory.CreateDirectory(root);
        var file = Path.Combine(root, Guid.NewGuid().ToString("N") + ".xlsx");
        try
        {
            var values = await Build(file, sheet, cells, c);
            return new(true, "Archivo nuevo comprobado en " + file + ". Cálculos " + Json.Write(values), true, new { file });
        }
        catch { File.Delete(file); throw; }
        finally { File.Delete(file + ".inspect.ndjson"); }
    }
}
