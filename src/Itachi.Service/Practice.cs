using Itachi.Hands;

namespace Itachi.Service;

/// <summary>Summarize verified techniques without replaying input, addresses, labels, or document content.</summary>
internal static class Practice
{
    internal static object[] Methods(Kernel k, Win32Window window)
    {
        var steps = k.Db.Query("""
            WITH outcomes AS (
                SELECT a.at, f.phase, a.capability,
                       json_extract(a.detail,'$.args.app') AS program,
                       json_extract(a.detail,'$.args.d') AS direction,
                       json_extract(a.detail,'$.args.method') AS operation,
                       json_type(a.detail,'$.args.sheet') AS sheet,
                       json_type(a.detail,'$.args.tab') AS tab,
                       json_type(a.detail,'$.args.press') AS press
                FROM ledger a JOIN ledger f ON f.action=a.action
                WHERE a.phase='allowed' AND f.phase IN ('verified','done-unverified','failed')
                AND a.capability IN ('view.scroll','input.act','window.manage','document.edit')
            ), methods AS (
                SELECT at, phase, CASE
                    WHEN capability='view.scroll' AND direction IN ('up','down','left','right','top','bottom') THEN 'scroll.' || direction
                    WHEN capability='document.edit' THEN operation
                    WHEN sheet IS NOT NULL THEN 'workbook_sheets'
                    WHEN tab IS NOT NULL THEN 'tab_focus'
                    WHEN press IS NOT NULL THEN 'screen_look + press'
                END AS method FROM outcomes
                WHERE lower(program) IN (lower($app),lower($name))
            )
            SELECT method, sum(phase='verified') AS good, sum(phase='failed') AS failed,
                   sum(phase='done-unverified') AS uncertain, max(at) AS latest
            FROM methods WHERE method IS NOT NULL GROUP BY method HAVING sum(phase='verified') > 0
            ORDER BY latest DESC
            """, new { app = window.App, name = Desk.Name(window) },
            r => (object)new { method = r.Str("method"), verified = r.Int("good"), failed = r.Int("failed"),
                unverified = r.Int("uncertain"), lastAttempt = r.Time("latest") });
        return [.. steps];
    }
}
