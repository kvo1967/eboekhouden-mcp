using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using EBoekhouden.Mcp.Api;
using EBoekhouden.Mcp.Mcp;
using static EBoekhouden.Mcp.Mcp.Schema;

namespace EBoekhouden.Mcp.Tools;

/// <summary>Read-only reports that aggregate many API calls server-side, so the model gets one compact answer.</summary>
public static class ReportTools
{
    // Largest page the API allows, to keep the number of list calls low.
    private const int PageSize = Schema.MaxLimit;

    // Number of single-mutation requests that run at the same time.
    private const int MaxParallel = 5;

    // Key used for amounts that belong to no relation (the API omits relationId or sends 0).
    private const int NoRelation = 0;

    public static IEnumerable<McpTool> Create(EBoekhoudenClient api)
    {
        yield return new McpTool(
            "totals_by_relation", "Totalen per relatie",
            "Telt facturen over een periode op per relatie en sorteert van hoog naar laag (exclusief btw). " +
            "kind=costs: ontvangen inkoopfacturen per crediteur (mutatiesoort 1). " +
            "kind=revenue: verstuurde verkoopfacturen per debiteur (mutatiesoort 2). " +
            "Kan bij veel facturen enkele seconden duren.",
            Object([
                ("kind", Str("costs = kosten per crediteur, revenue = omzet per debiteur.", "costs", "revenue")),
                ("dateFrom", Date("Begin van de periode.")),
                ("dateTo", Date("Einde van de periode (inclusief).")),
                ("top", Int("Alleen de grootste N relaties tonen (standaard alle).", 1))
            ], "kind", "dateFrom", "dateTo"),
            (a, ct) => TotalsByRelationAsync(api, a, ct));

        yield return new McpTool(
            "ledger_breakdown", "Uitsplitsing per grootboekrekening en relatie",
            "Splitst voor een periode alle boekingen op per grootboekrekening en daarbinnen per relatie (excl. btw, " +
            "debet = positief). Controleert per rekening het totaal tegen het saldo van e-Boekhouden. " +
            "Handig om te zien wat er op een rekening staat, en als basis voor overboekingen. " +
            "Leeg 'ledgerIds' = alle rekeningen met category (standaard VW).",
            Object([
                ("dateFrom", Date("Begin van de periode.")),
                ("dateTo", Date("Einde van de periode (inclusief).")),
                ("ledgerIds", Array(Int("Grootboek-ID."), "Alleen deze rekeningen (optioneel).")),
                ("category", Str("Alleen rekeningen van deze categorie als ledgerIds leeg is (standaard VW).",
                    "VW", "BAL", "FIN", "DEB", "CRED"))
            ], "dateFrom", "dateTo"),
            (a, ct) => LedgerBreakdownAsync(api, a, ct));
    }

    /// <summary>Ids of all mutations in the period (paged; dates re-checked locally as a safety net).</summary>
    private static async Task<List<int>> MutationIdsAsync(EBoekhoudenClient api, string from, string to, int? type, CancellationToken ct)
    {
        var ids = new List<int>();
        for (var offset = 0; ; offset += PageSize)
        {
            var q = new Query().Add("type", type).DateRange("date", from, to).Add("limit", PageSize).Add("offset", offset);
            var page = await api.GetAsync("/v1/mutation", q, ct);
            var items = page?["items"] as JsonArray ?? [];
            foreach (var item in items)
            {
                var date = item?["date"]?.GetValue<string>() ?? "";
                if (string.CompareOrdinal(date, from) >= 0 && string.CompareOrdinal(date, to) <= 0)
                    ids.Add(item!["id"]!.GetValue<int>());
            }
            // The API's "count" is the number of items on this page, not the total: only a short page is the last one.
            if (items.Count < PageSize) break;
        }
        return ids;
    }

    private static async Task<string> LedgerBreakdownAsync(EBoekhoudenClient api, ToolArgs a, CancellationToken ct)
    {
        var from = a.Date("dateFrom") ?? throw new ToolInputException("'dateFrom' is verplicht.");
        var to = a.Date("dateTo") ?? throw new ToolInputException("'dateTo' is verplicht.");

        // Ledger metadata (code/name/category) for all ledgers.
        var ledgers = new Dictionary<int, (string Code, string Name, string Category)>();
        var ledgerPage = await api.GetAsync("/v1/ledger", new Query().Add("limit", PageSize), ct);
        foreach (var l in ledgerPage?["items"] as JsonArray ?? [])
            ledgers[l!["id"]!.GetValue<int>()] = (l["code"]?.GetValue<string>() ?? "?",
                l["description"]?.GetValue<string>() ?? "", l["category"]?.GetValue<string>() ?? "");

        HashSet<int> wanted;
        if (a.Raw["ledgerIds"] is JsonArray arr && arr.Count > 0)
            wanted = arr.Select(n => n!.GetValue<int>()).ToHashSet();
        else
        {
            var cat = a.Str("category") ?? "VW";
            wanted = ledgers.Where(kv => kv.Value.Category == cat).Select(kv => kv.Key).ToHashSet();
        }

        // ledger -> relation -> (count, amount)
        var sums = new ConcurrentDictionary<(int Ledger, int Relation), decimal[]>();
        void AddTo(int ledger, int relation, decimal amount)
        {
            if (!wanted.Contains(ledger)) return;
            var s = sums.GetOrAdd((ledger, relation), _ => new decimal[2]);
            lock (s) { s[0]++; s[1] += amount; }
        }

        var ids = await MutationIdsAsync(api, from, to, null, ct);
        await Parallel.ForEachAsync(ids, new ParallelOptions { MaxDegreeOfParallelism = MaxParallel, CancellationToken = ct },
            async (id, token) =>
            {
                var m = await api.GetAsync($"/v1/mutation/{id}", null, token);
                if (m is null) return;
                var type = m["type"]?.GetValue<int>() ?? 0;
                var relation = m["relationId"]?.GetValue<int>() ?? NoRelation;
                var inclVat = string.Equals(m["inExVat"]?.GetValue<string>(), "IN", StringComparison.OrdinalIgnoreCase);
                // Rows are debited for purchases/payments out/money out; credited for sales/payments in/money in/memorial.
                var sign = type switch
                {
                    MutationType.InvoiceReceived or MutationType.InvoicePaymentSent or MutationType.MoneySpent => 1m,
                    _ => -1m
                };
                decimal rowTotal = 0;
                foreach (var row in m["rows"] as JsonArray ?? [])
                {
                    var amount = row?["amount"]?.GetValue<decimal>() ?? 0;
                    var vat = row?["vatAmount"]?.GetValue<decimal>() ?? 0;
                    var excl = inclVat ? amount - vat : amount;
                    var rowRelation = row?["relationId"]?.GetValue<int>() ?? relation;
                    AddTo(row?["ledgerId"]?.GetValue<int>() ?? 0, rowRelation, sign * excl);
                    rowTotal += excl;
                }
                // Memorial: the main ledger is the counter side of the rows.
                if (type == MutationType.Memorial) AddTo(m["ledgerId"]?.GetValue<int>() ?? 0, relation, rowTotal);
            });

        // Relation codes for display.
        var relNames = new Dictionary<int, string>();
        var relPage = await api.GetAsync("/v1/relation", new Query().Add("limit", PageSize), ct);
        foreach (var r in relPage?["items"] as JsonArray ?? [])
        {
            var name = r?["name"]?.GetValue<string>();
            relNames[r!["id"]!.GetValue<int>()] = string.IsNullOrWhiteSpace(name) ? r["code"]?.GetValue<string>() ?? "?" : name!;
        }

        string Eur(decimal d) => d.ToString("N2", CultureInfo.InvariantCulture).Replace(",", "#").Replace(".", ",").Replace("#", ".");

        var sb = new StringBuilder($"Uitsplitsing per grootboekrekening, {from} t/m {to} ({ids.Count} boekingen doorgelopen)\n");
        var byLedger = sums.GroupBy(kv => kv.Key.Ledger)
            .OrderBy(g => ledgers.TryGetValue(g.Key, out var l) ? l.Code : "~");
        foreach (var g in byLedger)
        {
            var (code, name, _) = ledgers.TryGetValue(g.Key, out var l) ? l : ("?", $"id {g.Key}", "");
            var total = g.Sum(kv => kv.Value[1]);
            var balance = (await api.GetAsync($"/v1/ledger/{g.Key}/balance", new Query().Add("from", from).Add("to", to), ct))?["balance"]?.GetValue<decimal>();
            var check = balance is null ? "" : balance == total ? " ✓" : $" ⚠ saldo e-Boekhouden € {Eur(balance.Value)}";
            sb.Append($"\n### {code} {name} (id {g.Key}) — € {Eur(total)}{check}\n");
            sb.Append("| Relatie | Regels | Bedrag |\n|---|---|---|\n");
            foreach (var kv in g.OrderByDescending(kv => Math.Abs(kv.Value[1])))
            {
                var rel = kv.Key.Relation == NoRelation ? "(geen relatie)" : $"{relNames.GetValueOrDefault(kv.Key.Relation, "?")} (id {kv.Key.Relation})";
                sb.Append($"| {rel} | {kv.Value[0]} | € {Eur(kv.Value[1])} |\n");
            }
        }
        if (sums.IsEmpty) sb.Append("\nGeen boekingen gevonden op de gekozen rekeningen.");
        return sb.ToString();
    }

    private sealed class Totals
    {
        public int Count;
        public decimal Excl, Vat;
    }

    private static async Task<string> TotalsByRelationAsync(EBoekhoudenClient api, ToolArgs a, CancellationToken ct)
    {
        var kind = a.RequiredStr("kind");
        var type = kind switch
        {
            "costs" => MutationType.InvoiceReceived,
            "revenue" => MutationType.InvoiceSent,
            _ => throw new ToolInputException("kind moet 'costs' of 'revenue' zijn.")
        };
        var from = a.Date("dateFrom") ?? throw new ToolInputException("'dateFrom' is verplicht.");
        var to = a.Date("dateTo") ?? throw new ToolInputException("'dateTo' is verplicht.");
        if (string.CompareOrdinal(from, to) > 0) throw new ToolInputException("dateFrom ligt na dateTo.");
        var top = a.Int("top");

        // 1. All mutation ids of this type in the period.
        var ids = await MutationIdsAsync(api, from, to, type, ct);

        if (ids.Count == 0) return $"Geen {(type == MutationType.InvoiceReceived ? "inkoop" : "verkoop")}facturen gevonden van {from} t/m {to}.";

        // 2. The list has no relation or VAT split, so fetch each mutation (bounded parallelism).
        var byRelation = new ConcurrentDictionary<int, Totals>();
        await Parallel.ForEachAsync(ids, new ParallelOptions { MaxDegreeOfParallelism = MaxParallel, CancellationToken = ct },
            async (id, token) =>
            {
                var m = await api.GetAsync($"/v1/mutation/{id}", null, token);
                if (m is null) return;
                var relationId = m["relationId"]?.GetValue<int>() ?? NoRelation;
                var inclVat = string.Equals(m["inExVat"]?.GetValue<string>(), "IN", StringComparison.OrdinalIgnoreCase);
                decimal excl = 0, vat = 0;
                foreach (var row in m["rows"] as JsonArray ?? [])
                {
                    var amount = row?["amount"]?.GetValue<decimal>() ?? 0;
                    var rowVat = row?["vatAmount"]?.GetValue<decimal>() ?? 0;
                    excl += inclVat ? amount - rowVat : amount;
                    vat += rowVat;
                }
                var t = byRelation.GetOrAdd(relationId, _ => new Totals());
                lock (t)
                {
                    t.Count++;
                    t.Excl += excl;
                    t.Vat += vat;
                }
            });

        // 3. Resolve relation names.
        var names = new ConcurrentDictionary<int, string>();
        await Parallel.ForEachAsync(byRelation.Keys.Where(k => k != NoRelation),
            new ParallelOptions { MaxDegreeOfParallelism = MaxParallel, CancellationToken = ct },
            async (id, token) =>
            {
                try
                {
                    var r = await api.GetAsync($"/v1/relation/{id}", null, token);
                    names[id] = r?["name"]?.GetValue<string>() is { Length: > 0 } n ? n : $"relatie {id}";
                }
                catch (EBoekhoudenApiException)
                {
                    names[id] = $"relatie {id} (niet gevonden)";
                }
            });

        // 4. Table, highest first.
        var rows = byRelation
            .Select(kv => (Name: kv.Key == NoRelation ? "(geen relatie)" : names.GetValueOrDefault(kv.Key, $"relatie {kv.Key}"),
                Id: kv.Key, T: kv.Value))
            .OrderByDescending(r => r.T.Excl)
            .ToList();
        var shown = top is { } n2 ? rows.Take(n2).ToList() : rows;

        string Eur(decimal d) => d.ToString("N2", CultureInfo.InvariantCulture)
            .Replace(",", "#").Replace(".", ",").Replace("#", "."); // nl notation without needing ICU

        var label = type == MutationType.InvoiceReceived ? "Kosten per crediteur" : "Omzet per debiteur";
        var sb = new StringBuilder($"{label}, {from} t/m {to} ({ids.Count} facturen, {rows.Count} relaties)\n\n");
        sb.Append("| # | Relatie | Facturen | Excl. btw | Btw | Incl. btw |\n|---|---|---|---|---|---|\n");
        var i = 0;
        foreach (var r in shown)
        {
            sb.Append($"| {++i} | {r.Name} (id {r.Id}) | {r.T.Count} | € {Eur(r.T.Excl)} | € {Eur(r.T.Vat)} | € {Eur(r.T.Excl + r.T.Vat)} |\n");
        }
        if (shown.Count < rows.Count)
        {
            var rest = rows.Skip(shown.Count).ToList();
            sb.Append($"| | overige {rest.Count} relaties | {rest.Sum(r => r.T.Count)} | € {Eur(rest.Sum(r => r.T.Excl))} | € {Eur(rest.Sum(r => r.T.Vat))} | € {Eur(rest.Sum(r => r.T.Excl + r.T.Vat))} |\n");
        }
        var excl = rows.Sum(r => r.T.Excl);
        var vatTotal = rows.Sum(r => r.T.Vat);
        sb.Append($"| | **Totaal** | {ids.Count} | **€ {Eur(excl)}** | € {Eur(vatTotal)} | € {Eur(excl + vatTotal)} |\n");
        return sb.ToString();
    }
}
