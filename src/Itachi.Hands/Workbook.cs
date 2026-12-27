using System.Runtime.InteropServices;
using Itachi.Core.Guardian;

namespace Itachi.Hands;

public sealed partial class HandsService
{
    public sealed record SheetView(string Active, string[] Visible, int Column, int Row);
    public static bool WorkbookWindow(nint h) => Win.Class(h) == "XLMAIN";

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern nint FindWindowExW(nint parent, nint after, string className, string? name);

    [DllImport("oleacc.dll")]
    static extern int AccessibleObjectFromWindow(nint window, uint objectId, ref Guid iid,
        [MarshalAs(UnmanagedType.IDispatch)] out object native);

    // Bind to the exact visible workbook window. Never start Office, open a file or edit a cell.
    static object WorkbookView(nint h)
        => WorkbookInterface(h, requireActive: true);

    static object WorkbookInterface(nint h, bool requireActive)
    {
        Guard(h);
        if (!WorkbookWindow(h) || (requireActive && (Win.GetForegroundWindow() != h || Win.IsIconic(h))))
            throw new InvalidOperationException("La ventana del libro no está activa.");
        var desk = FindWindowExW(h, 0, "XLDESK", null);
        var grid = desk == 0 ? 0 : FindWindowExW(desk, 0, "EXCEL7", null);
        var iid = new Guid("00020400-0000-0000-C000-000000000046");
        if (grid == 0 || AccessibleObjectFromWindow(grid, 0xFFFFFFF0, ref iid, out var native) != 0 ||
            native == null || unchecked((uint)(int)((dynamic)native).Hwnd) != unchecked((uint)h))
            throw new InvalidOperationException("Excel no expuso el libro de la ventana activa.");
        return native;
    }

    public static SheetView Sheets(nint h)
    {
        dynamic view = WorkbookView(h);
        dynamic sheet = view.ActiveSheet;
        dynamic sheets = sheet.Parent.Sheets;
        var names = new List<string>();
        for (int i = 1, count = (int)sheets.Count; i <= count; i++)
        {
            dynamic item = sheets.Item(i);
            if ((int)item.Visible == -1) names.Add((string)item.Name);
        }
        return new((string)sheet.Name, names.ToArray(), (int)view.ScrollColumn, (int)view.ScrollRow);
    }

    public static Outcome SelectSheet(nint h, string name, CancellationToken c)
    {
        c.ThrowIfCancellationRequested();
        var before = Sheets(h);
        var match = before.Visible.FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (match == null) return new(false, "La hoja no figura entre las visibles. Vuelve a consultar las hojas.");
        if (match != before.Active)
        {
            dynamic view = WorkbookView(h);
            dynamic sheet = view.ActiveSheet.Parent.Sheets.Item(match);
            if ((int)sheet.Visible != -1 || Win.GetForegroundWindow() != h) return new(false, "Cambió el libro.");
            c.ThrowIfCancellationRequested();
            sheet.Activate();
        }
        var after = Sheets(h);
        var ok = after.Active == match && Win.GetForegroundWindow() == h;
        return new(ok, ok ? $"Hoja activa: {after.Active}." : "No se confirmó la hoja solicitada.", ok, new { before.Active, selected = after.Active });
    }

    public sealed record CellInfo(long Window, string Book, string Sheet, string Cell, string Display, string? Formula, bool Empty,
        string? ValueDigest = null);
    static dynamic SingleCell(dynamic sheet, string address)
    {
        if (string.IsNullOrEmpty(address) || !address.All(char.IsAsciiLetterOrDigit))
            throw new ArgumentException("Usa una celda individual en notación A1.");
        dynamic cell = sheet.Range[address];
        if ((long)cell.CountLarge != 1L || (bool)cell.MergeCells ||
            !string.Equals((string)cell.Address[false, false], address, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("La referencia no es una celda individual de la hoja activa.");
        return cell;
    }

    public static CellInfo InspectCell(nint h, string address)
    {
        dynamic view = WorkbookView(h);
        dynamic sheet = view.ActiveSheet;
        dynamic cell = SingleCell(sheet, address);
        object? value = cell.Value2;
        return new(h.ToInt64(), (string)sheet.Parent.FullName, (string)sheet.Name, address, (string)cell.Text,
            (bool)cell.HasFormula ? (string)cell.Formula : null, value == null && !(bool)cell.HasFormula,
            Itachi.Core.Ids.Hash(Itachi.Core.Json.Write(value)));
    }

    public static bool CurrentWorkbook(nint h, string path)
        => MatchesWorkbook(h, path, requireActive: true);

    // Background access is limited to identifying the workbook, never reading or editing cells.
    static bool MatchesWorkbook(nint h, string path, bool requireActive)
    {
        try
        {
            dynamic view = WorkbookInterface(h, requireActive);
            var fullName = (string)view.ActiveSheet.Parent.FullName;
            return string.Equals(fullName, path, StringComparison.OrdinalIgnoreCase) &&
                (!requireActive || (Win.GetForegroundWindow() == h && !Win.IsIconic(h)));
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException) { return false; }
    }

    static Win32Window? FindWorkbook(string path, IEnumerable<Win32Window> windows)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        if (!Path.IsPathFullyQualified(path) || name.Length == 0) return null;
        return windows.FirstOrDefault(w => WorkbookWindow(w.Handle) &&
            w.Title.Contains(name, StringComparison.OrdinalIgnoreCase) &&
            MatchesWorkbook(w.Handle, path, requireActive: false));
    }

    public static async Task<Win32Window?> ShowWorkbook(string path, CancellationToken c)
    {
        c.ThrowIfCancellationRequested();
        if (!InputArmed || FindWorkbook(path, Desk.All()) is not { } target) return null;
        if (!await Desk.Present(target, c) || !CurrentWorkbook(target.Handle, path)) return null;
        return Desk.Of(target.Handle);
    }

    public static Outcome ClearCells(CellInfo[] inspected, CancellationToken c)
    {
        c.ThrowIfCancellationRequested();
        if (inspected.Length == 0) return new(false, "Falta identificar las celdas.");
        var first = inspected[0];
        var h = (nint)first.Window;
        dynamic view = WorkbookView(h);
        dynamic sheet = view.ActiveSheet;
        bool Available() => (string)sheet.Parent.FullName == first.Book && (string)sheet.Name == first.Sheet &&
            !(bool)sheet.Parent.ReadOnly && !(bool)sheet.ProtectContents && (int)view.SelectedSheets.Count == 1 &&
            (string)view.ActiveSheet.Name == first.Sheet && Win.GetForegroundWindow() == h;
        if (!Available()) return new(false, "Verifica el libro, la protección y que solo haya una hoja seleccionada.");
        dynamic? range = null;
        foreach (var item in inspected)
        {
            c.ThrowIfCancellationRequested();
            if (item.Window != first.Window || item.Book != first.Book || item.Sheet != first.Sheet ||
                InspectCell(h, item.Cell) != item) return new(false, "Cambió la selección o el contenido.");
            dynamic cell = SingleCell(sheet, item.Cell);
            if ((bool)cell.HasArray) return new(false, "La selección incluye una fórmula matricial.");
            range = range is null ? cell : sheet.Application.Union(range, cell);
        }
        if (!Available() || range is null || (long)range.CountLarge != inspected.Length ||
            inspected.Any(item => InspectCell(h, item.Cell) != item))
            return new(false, "La selección cambió antes de borrar.");
        c.ThrowIfCancellationRequested();
        range.ClearContents();
        var addresses = inspected.Select(x => x.Cell).ToArray();
        var verified = Available() && addresses.All(cell => InspectCell(h, cell) is { Empty: true } current &&
            current.Sheet == first.Sheet && current.Book == first.Book);
        return new(true, verified ? $"Contenido borrado en {first.Sheet} · {string.Join(", ", addresses)}."
            : "Excel recibió el borrado. No pude verificar todas las celdas.", verified, new { first.Sheet, addresses });
    }

    public static bool LocalFormula(string formula)
    {
        if (!formula.StartsWith('=') || formula.Length < 2 || formula.Any(char.IsControl) ||
            formula.IndexOfAny(['[', ']', '|', '!', '\\']) >= 0) return false;
        var compact = string.Concat(formula.Where(ch => !char.IsWhiteSpace(ch))).ToUpperInvariant();
        return !new[] { "WEBSERVICE(", "HYPERLINK(", "RTD(", "CALL(", "REGISTER.ID(", "EXEC(", "IMAGE(", "SQL.REQUEST(", "INDIRECT(", "PY(" }
            .Any(f => compact.Contains(f, StringComparison.Ordinal));
    }

    public static Outcome AddFormula(CellInfo expected, string formula, CancellationToken c)
    {
        if (!LocalFormula(formula)) return new(false, "Solo admito fórmulas locales de esta hoja sin conexiones externas.");
        var h = (nint)expected.Window;
        if (!expected.Empty || InspectCell(h, expected.Cell) != expected) return new(false, "La celda está ocupada o el libro cambió.");
        dynamic view = WorkbookView(h);
        dynamic sheet = view.ActiveSheet;
        dynamic cell = SingleCell(sheet, expected.Cell);
        if ((string)sheet.Parent.FullName != expected.Book || (string)sheet.Name != expected.Sheet ||
            (bool)sheet.Parent.ReadOnly || (bool)sheet.ProtectContents || cell.Value2 != null || (bool)cell.HasFormula ||
            Win.GetForegroundWindow() != h) return new(false, "La celda ya no está disponible.");
        c.ThrowIfCancellationRequested();
        cell.Formula = formula;
        cell.Calculate();
        var actual = (string)cell.Formula;
        var display = (string)cell.Text;
        var ok = string.Equals(actual, formula, StringComparison.OrdinalIgnoreCase) && !display.StartsWith('#');
        return new(true, $"Excel muestra {display} en {expected.Sheet}, {expected.Cell}. Fórmula leída: {actual}.", ok);
    }

    public static Outcome ScrollSheet(nint h, string direction, bool little, CancellationToken c)
    {
        c.ThrowIfCancellationRequested();
        var before = Sheets(h);
        dynamic view = WorkbookView(h);
        var horizontal = direction is "left" or "right";
        var forward = direction is "down" or "right";
        var amount = little ? 1 : Math.Max(1, (int)(horizontal ? view.VisibleRange.Columns.Count : view.VisibleRange.Rows.Count) - 1);
        var position = horizontal ? before.Column : before.Row;
        var limit = (int)(horizontal ? view.ActiveSheet.Columns.Count : view.ActiveSheet.Rows.Count);
        var next = direction switch
        {
            "top" => 1,
            "bottom" => (int)view.ActiveSheet.UsedRange.Row + (int)view.ActiveSheet.UsedRange.Rows.Count - 1,
            "up" or "down" or "left" or "right" => Math.Clamp(position + (forward ? amount : -amount), 1, limit),
            _ => throw new ArgumentOutOfRangeException(nameof(direction))
        };
        c.ThrowIfCancellationRequested();
        if (Win.GetForegroundWindow() != h || (string)view.ActiveSheet.Name != before.Active) return new(false, "Cambió la hoja.");
        if (horizontal) view.ScrollColumn = next;
        else view.ScrollRow = next;
        var after = Sheets(h);
        var current = horizontal ? after.Column : after.Row;
        var ok = before.Active == after.Active && Win.GetForegroundWindow() == h &&
            (current == next || direction == "top" && current == (int)view.SplitRow + 1 ||
                direction == "left" && current == (int)view.SplitColumn + 1);
        return new(ok, $"Excel · {after.Active} · fila {after.Row}, columna {after.Column}.", ok,
            new { direction, position, next, current });
    }
}
