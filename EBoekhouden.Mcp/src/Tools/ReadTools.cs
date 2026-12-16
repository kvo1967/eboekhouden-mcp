using EBoekhouden.Mcp.Api;
using EBoekhouden.Mcp.Mcp;
using static EBoekhouden.Mcp.Mcp.Schema;

namespace EBoekhouden.Mcp.Tools;

/// <summary>Read-only tools. These never change anything in the administration.</summary>
public static class ReadTools
{
    public static IEnumerable<McpTool> Create(EBoekhoudenClient api)
    {
        yield return new McpTool(
            "list_administrations", "Administraties",
            "Toont de administratie(s) waar de API-token toegang toe heeft, inclusief gekoppelde administraties. " +
            "Werkt alleen met een accountantsaccount; anders geeft de API fout EP_001. Een gewoon token hoort bij één administratie.",
            Object(("includeLinked", Bool("Ook gekoppelde administraties tonen (standaard false)."))),
            async (a, ct) =>
            {
                var own = ToolText.Format(await api.GetAsync("/v1/administration", null, ct));
                if (a.Bool("includeLinked") != true) return own;
                var linked = ToolText.Format(await api.GetAsync("/v1/administration/linked", null, ct));
                return $"Eigen administratie:\n{own}\n\nGekoppelde administraties:\n{linked}";
            });

        yield return new McpTool(
            "list_ledgers", "Grootboekrekeningen",
            "Zoekt grootboekrekeningen. Gebruik dit om het ID van een rekening te vinden (nodig bij mutaties en facturen). " +
            "Categorieën: BAL (balans), VW (verlies & winst), FIN (bank/kas), DEB (debiteuren), CRED (crediteuren), " +
            "AF6/AF19/AFOVERIG/VOOR/BTWRC/AF (btw-rekeningen).",
            Object(
                ("code", Str("Exacte grootboekcode, bijv. '8000'.")),
                ("category", Str("Categorie.", "BAL", "VW", "FIN", "DEB", "CRED", "AF6", "AF19", "AFOVERIG", "VOOR", "BTWRC", "AF")),
                Limit, Offset),
            async (a, ct) =>
            {
                var q = new Query().Add("code", a.Str("code")).Add("category", a.Str("category"))
                    .Add("limit", a.Int("limit")).Add("offset", a.Int("offset"));
                return ToolText.Format(await api.GetAsync("/v1/ledger", q, ct), a);
            });

        yield return new McpTool(
            "get_ledger", "Grootboekrekening",
            "Haalt één grootboekrekening op, inclusief groep.",
            Object([("id", Int("ID van de grootboekrekening."))], "id"),
            async (a, ct) => ToolText.Format(await api.GetAsync($"/v1/ledger/{a.RequiredInt("id")}", null, ct)));

        yield return new McpTool(
            "get_ledger_balance", "Saldo grootboekrekening",
            "Geeft het saldo van een grootboekrekening. Alleen 'to': saldo op die datum. Met 'from' én 'to': " +
            "het verschil (mutatie) over die periode, handig voor omzet of kosten per maand/kwartaal.",
            Object([
                ("id", Int("ID van de grootboekrekening.")),
                ("from", Date("Begindatum van de periode (optioneel).")),
                ("to", Date("Einddatum (inclusief).")),
                ("costCenterId", Int("Alleen voor deze kostenplaats (optioneel)."))
            ], "id"),
            async (a, ct) =>
            {
                var q = new Query().Add("from", a.Date("from")).Add("to", a.Date("to")).Add("costCenterId", a.Int("costCenterId"));
                return ToolText.Format(await api.GetAsync($"/v1/ledger/{a.RequiredInt("id")}/balance", q, ct));
            });

        yield return new McpTool(
            "list_relations", "Relaties",
            "Zoekt relaties (klanten en leveranciers). 'nameContains' zoekt op een deel van de naam.",
            Object(
                ("nameContains", Str("Deel van de (bedrijfs)naam, hoofdletterongevoelig zoeken.")),
                ("name", Str("Exacte (bedrijfs)naam.")),
                ("code", Str("Relatiecode.")),
                ("type", Str("B = bedrijf, P = particulier.", "B", "P")),
                ("email", Str("E-mailadres.")),
                ("city", Str("Plaats.")),
                Limit, Offset),
            async (a, ct) =>
            {
                var q = new Query().Contains("name", a.Str("nameContains")).Add("name", a.Str("name"))
                    .Add("code", a.Str("code")).Add("type", a.Str("type")).Add("email", a.Str("email"))
                    .Add("city", a.Str("city")).Add("limit", a.Int("limit")).Add("offset", a.Int("offset"));
                return ToolText.Format(await api.GetAsync("/v1/relation", q, ct), a);
            });

        yield return new McpTool(
            "get_relation", "Relatie",
            "Haalt alle gegevens van één relatie op (adres, e-mail, IBAN, btw-nummer, betaaltermijn).",
            Object([("id", Int("ID van de relatie."))], "id"),
            async (a, ct) => ToolText.Format(await api.GetAsync($"/v1/relation/{a.RequiredInt("id")}", null, ct)));

        yield return new McpTool(
            "list_mutations", "Mutaties (boekingen)",
            "Zoekt mutaties (boekingen) in de administratie. " + ToolText.MutationTypes,
            Object(
                ("type", IntEnum("Alleen deze mutatiesoort (1-7).", MutationType.All)),
                ("dateFrom", Date("Vanaf deze datum (inclusief).")),
                ("dateTo", Date("Tot en met deze datum.")),
                ("invoiceNumber", Str("Factuurnummer.")),
                ("descriptionContains", Str("Deel van de omschrijving.")),
                Limit, Offset),
            async (a, ct) =>
            {
                var q = new Query().Add("type", a.Int("type"))
                    .DateRange("date", a.Date("dateFrom"), a.Date("dateTo"))
                    .Add("invoiceNumber", a.Str("invoiceNumber")).Contains("description", a.Str("descriptionContains"))
                    .Add("limit", a.Int("limit")).Add("offset", a.Int("offset"));
                return ToolText.Format(await api.GetAsync("/v1/mutation", q, ct), a);
            });

        yield return new McpTool(
            "get_mutation", "Mutatie",
            "Haalt één mutatie op, inclusief alle regels en btw-bedragen.",
            Object([("id", Int("Mutatienummer."))], "id"),
            async (a, ct) => ToolText.Format(await api.GetAsync($"/v1/mutation/{a.RequiredInt("id")}", null, ct)));

        yield return new McpTool(
            "list_outstanding_invoices", "Openstaande posten",
            "Toont openstaande facturen: debiteuren (D, nog te ontvangen) of crediteuren (C, nog te betalen), " +
            "met totaal, betaald en openstaand bedrag.",
            Object([
                ("credDeb", Str("D = debiteuren (te ontvangen), C = crediteuren (te betalen).", "D", "C")),
                ("invoiceNumber", Str("Alleen dit factuurnummer.")),
                Limit, Offset
            ], "credDeb"),
            async (a, ct) =>
            {
                var q = new Query().Add("credDeb", a.RequiredStr("credDeb")).Add("invoiceNumber", a.Str("invoiceNumber"))
                    .Add("limit", a.Int("limit")).Add("offset", a.Int("offset"));
                return ToolText.Format(await api.GetAsync("/v1/mutation/invoice/outstanding", q, ct), a);
            });

        yield return new McpTool(
            "list_invoices", "Verkoopfacturen",
            "Zoekt verkoopfacturen die met de factuurmodule van e-Boekhouden zijn gemaakt (met PDF-link).",
            Object(
                ("relationId", Int("Alleen facturen van deze relatie.")),
                ("invoiceNumber", Str("Factuurnummer.")),
                ("dateFrom", Date("Vanaf factuurdatum.")),
                ("dateTo", Date("Tot en met factuurdatum.")),
                Limit, Offset),
            async (a, ct) =>
            {
                var q = new Query().Add("relationId", a.Int("relationId")).Add("invoiceNumber", a.Str("invoiceNumber"))
                    .DateRange("date", a.Date("dateFrom"), a.Date("dateTo"))
                    .Add("limit", a.Int("limit")).Add("offset", a.Int("offset"));
                return ToolText.Format(await api.GetAsync("/v1/invoice", q, ct), a);
            });

        yield return new McpTool(
            "get_invoice", "Verkoopfactuur",
            "Haalt één verkoopfactuur op, inclusief regels en PDF-link.",
            Object([("id", Int("ID van de factuur."))], "id"),
            async (a, ct) => ToolText.Format(await api.GetAsync($"/v1/invoice/{a.RequiredInt("id")}", null, ct)));

        yield return new McpTool(
            "list_products", "Artikelen",
            "Zoekt artikelen/producten voor op facturen.",
            Object(("code", Str("Artikelcode.")), ("descriptionContains", Str("Deel van de omschrijving.")), Limit, Offset),
            async (a, ct) =>
            {
                var q = new Query().Add("code", a.Str("code")).Contains("description", a.Str("descriptionContains"))
                    .Add("limit", a.Int("limit")).Add("offset", a.Int("offset"));
                return ToolText.Format(await api.GetAsync("/v1/product", q, ct), a);
            });

        yield return new McpTool(
            "list_cost_centers", "Kostenplaatsen",
            "Toont de kostenplaatsen.",
            Object(Limit, Offset),
            async (a, ct) =>
            {
                var q = new Query().Add("limit", a.Int("limit")).Add("offset", a.Int("offset"));
                return ToolText.Format(await api.GetAsync("/v1/costcenter", q, ct), a);
            });

        yield return new McpTool(
            "list_templates", "Sjablonen en eenheden",
            "Toont factuursjablonen (nodig als templateId bij een factuur), e-mailsjablonen of eenheden.",
            Object([("kind", Str("Welke lijst.", "invoice", "email", "unit"))], "kind"),
            async (a, ct) =>
            {
                var path = a.RequiredStr("kind") switch
                {
                    "invoice" => "/v1/invoicetemplate",
                    "email" => "/v1/emailtemplate",
                    "unit" => "/v1/unit",
                    var k => throw new ToolInputException($"Onbekende soort '{k}'. Kies invoice, email of unit.")
                };
                return ToolText.Format(await api.GetAsync(path, null, ct));
            });
    }
}
