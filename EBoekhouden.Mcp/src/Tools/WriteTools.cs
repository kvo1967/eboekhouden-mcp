using System.Text.Json.Nodes;
using EBoekhouden.Mcp.Api;
using EBoekhouden.Mcp.Mcp;
using static EBoekhouden.Mcp.Mcp.Schema;

namespace EBoekhouden.Mcp.Tools;

/// <summary>
/// Tools that change the administration. Only registered when EBOEKHOUDEN_ALLOW_WRITES=true.
/// Every tool supports dryRun=true, which returns the request body without sending it.
/// </summary>
public static class WriteTools
{
    private static readonly (string, JsonObject) DryRunParam =
        ("dryRun", Bool("Alleen tonen wat er verstuurd zou worden, zonder iets aan te maken (standaard false)."));

    private static readonly (string, JsonObject)[] RelationFields =
    [
        ("type", Str("B = bedrijf (standaard), P = particulier.", "B", "P")),
        ("code", Str("Relatiecode; wordt automatisch gemaakt als je hem leeg laat.")),
        ("name", Str("(Bedrijfs)naam.")),
        ("contact", Str("Contactpersoon.")),
        ("salutation", Str("Aanhef.")),
        ("address", Str("Adres.")),
        ("postalCode", Str("Postcode.")),
        ("city", Str("Plaats.")),
        ("country", Str("Land.")),
        ("phoneNumber", Str("Telefoonnummer.")),
        ("mobilePhoneNumber", Str("Mobiel nummer.")),
        ("emailAddress", Str("E-mailadres.")),
        ("emailAddressInvoice", Str("E-mailadres voor facturen.")),
        ("emailAddressReminder", Str("E-mailadres voor herinneringen.")),
        ("website", Str("Website.")),
        ("vatNumber", Str("Btw-nummer.")),
        ("companyRegistrationNumber", Str("KvK-nummer.")),
        ("iban", Str("IBAN.")),
        ("bic", Str("BIC.")),
        ("termOfPayment", Int("Betaaltermijn in dagen.", 0)),
        ("ledgerId", Int("Standaard grootboekrekening voor deze relatie.")),
        ("note", Str("Notitie.")),
        ("inactive", Bool("Relatie inactief maken."))
    ];

    private static readonly JsonObject MutationRow = Object([
        ("ledgerId", Int("Tegenrekening (grootboek-ID), bijv. een kosten- of omzetrekening. Niet FIN/DEB/CRED bij soort 1, 2, 5, 6.")),
        ("amount", Num("Bedrag van de regel, incl. of excl. btw afhankelijk van inExVat.")),
        ("vatCode", Str(ToolText.VatCodeHelp, ToolText.VatCodes)),
        ("vatAmount", Num("Btw-bedrag; alleen bij vatCode AFW of AFW_VERK.")),
        ("description", Str("Omschrijving van de regel.")),
        ("invoiceNumber", Str("Factuurnummer; verplicht bij soort 3 en 4 (betaling van een factuur).")),
        ("relationId", Int("Relatie op regelniveau (bijv. bij betalingen).")),
        ("costCenterId", Int("Kostenplaats."))
    ], "amount", "vatCode");

    private static readonly JsonObject InvoiceItem = Object([
        ("description", Str("Omschrijving van de factuurregel.")),
        ("quantity", Num("Aantal (max. 4 decimalen).")),
        ("pricePerUnit", Num("Prijs per eenheid (incl. of excl. btw, afhankelijk van inExVat).")),
        ("vatCode", Str(ToolText.VatCodeHelp, ToolText.VatCodes)),
        ("ledgerId", Int("Omzetrekening (grootboek-ID).")),
        ("productId", Int("Bestaand artikel-ID (optioneel).")),
        ("unitId", Int("Eenheid-ID (optioneel).")),
        ("costCenterId", Int("Kostenplaats (optioneel).")),
        ("discountPercentage", Num("Kortingspercentage (niet samen met discountAmount).")),
        ("discountAmount", Num("Vaste korting op de prijs per eenheid (niet samen met discountPercentage)."))
    ], "description", "vatCode", "ledgerId");

    public static IEnumerable<McpTool> Create(EBoekhoudenClient api)
    {
        yield return new McpTool(
            "create_relation", "Relatie aanmaken",
            "Maakt een nieuwe relatie (klant of leverancier) aan. Zoek eerst met list_relations of hij al bestaat.",
            Object([.. RelationFields, DryRunParam], "name"),
            (a, ct) => SendAsync(api, HttpMethod.Post, "/v1/relation", a, RelationFields, ct),
            ReadOnly: false);

        yield return new McpTool(
            "update_relation", "Relatie wijzigen",
            "Wijzigt velden van een bestaande relatie. Alleen meegegeven velden worden aangepast.",
            Object([("id", Int("ID van de relatie.")), .. RelationFields, DryRunParam], "id"),
            (a, ct) => SendAsync(api, HttpMethod.Patch, $"/v1/relation/{a.RequiredInt("id")}", a, RelationFields, ct),
            ReadOnly: false, Destructive: true);

        (string, JsonObject)[] mutationFields =
        [
            ("type", IntEnum(ToolText.MutationTypes, MutationType.All)),
            ("date", Date("Boekdatum.")),
            ("ledgerId", Int("Hoofdrekening (grootboek-ID): bij soort 1/2 de crediteuren-/debiteurenrekening, " +
                             "bij 3-6 de bank- of kasrekening (FIN), bij 7 de memoriaalrekening.")),
            ("relationId", Int("Relatie; verplicht bij facturen (soort 1 en 2).")),
            ("invoiceNumber", Str("Factuurnummer; verplicht bij soort 1 en 2.")),
            ("description", Str("Omschrijving.")),
            ("inExVat", Str("Bedragen op de regels zijn inclusief (IN) of exclusief (EX) btw.", "IN", "EX")),
            ("termOfPayment", Int("Betaaltermijn in dagen (alleen bij facturen).", 0)),
            ("paymentReference", Str("Betalingskenmerk.")),
            ("entryNumber", Str("Boekstuknummer.")),
            ("rows", Array(MutationRow, "Boekingsregels.", minItems: 1))
        ];

        yield return new McpTool(
            "create_mutation", "Boeking maken",
            "Maakt een mutatie (boeking) aan, bijvoorbeeld een ontvangen inkoopfactuur (soort 1) of een bankbetaling. " +
            ToolText.MutationTypes + " Tip: gebruik eerst dryRun=true en laat de gebruiker de boeking controleren.",
            Object([.. mutationFields, DryRunParam], "type", "date", "ledgerId", "rows"),
            (a, ct) => SendAsync(api, HttpMethod.Post, "/v1/mutation", a, mutationFields, ct),
            ReadOnly: false);

        (string, JsonObject)[] invoiceFields =
        [
            ("relationId", Int("Klant (relatie-ID).")),
            ("templateId", Int("Factuursjabloon-ID (zie list_templates kind=invoice).")),
            ("date", Date("Factuurdatum (standaard vandaag).")),
            ("termOfPayment", Int("Betaaltermijn in dagen.", 0)),
            ("invoiceNumber", Str("Factuurnummer; moet op een cijfer eindigen. Leeg = volgend nummer.")),
            ("inExVat", Str("Prijzen inclusief (IN) of exclusief (EX, standaard) btw.", "IN", "EX")),
            ("reference", Str("Referentie / kenmerk.")),
            ("text", Str("Vrije tekst op de factuur.")),
            ("items", Array(InvoiceItem, "Factuurregels.", minItems: 1)),
            ("mutation", Object([
                ("ledgerId", Int("Debiteurenrekening (grootboek-ID) waarop de factuur wordt geboekt.")),
                ("description", Str("Omschrijving van de boeking.")),
                ("paymentReference", Str("Betalingskenmerk."))
            ], "ledgerId"))
        ];

        yield return new McpTool(
            "create_invoice", "Verkoopfactuur maken",
            "Maakt een verkoopfactuur aan in de factuurmodule. Met 'mutation' wordt hij ook direct geboekt. " +
            "De factuur wordt NIET gemaild; dat doe je zelf vanuit e-Boekhouden. Tip: eerst dryRun=true.",
            Object([.. invoiceFields, DryRunParam], "relationId", "templateId", "termOfPayment", "items"),
            (a, ct) => SendAsync(api, HttpMethod.Post, "/v1/invoice", a, invoiceFields, ct),
            ReadOnly: false);

        (string, JsonObject)[] ledgerFields =
        [
            ("code", Str("Grootboekcode, bijv. '4110'. Moet uniek zijn.")),
            ("description", Str("Naam van de rekening, bijv. 'AI-diensten en API's'.")),
            ("category", Str("Categorie: VW (verlies & winst) voor kosten/opbrengsten, BAL (balans), FIN (bank/kas), " +
                             "DEB, CRED, of een btw-categorie.",
                "BAL", "VW", "FIN", "DEB", "CRED", "AF6", "AF19", "AFOVERIG", "VOOR", "BTWRC", "AF")),
            ("group", Str("Groepcode (rubriek), bijv. '0410'. De groep moet al bestaan in e-Boekhouden; " +
                          "groepen aanmaken kan niet via de API."))
        ];

        yield return new McpTool(
            "create_ledger", "Grootboekrekening aanmaken",
            "Maakt een nieuwe grootboekrekening aan. Controleer eerst met list_ledgers dat de code nog vrij is.",
            Object([.. ledgerFields, DryRunParam], "code", "description", "category"),
            (a, ct) => SendAsync(api, HttpMethod.Post, "/v1/ledger", a, ledgerFields, ct),
            ReadOnly: false);

        yield return new McpTool(
            "update_ledger", "Grootboekrekening wijzigen",
            "Wijzigt code, naam, categorie of groep van een bestaande grootboekrekening. " +
            "Bestaande boekingen blijven op deze rekening staan; alleen de eigenschappen veranderen.",
            Object([("id", Int("ID van de grootboekrekening.")), .. ledgerFields, DryRunParam], "id"),
            (a, ct) => SendAsync(api, HttpMethod.Patch, $"/v1/ledger/{a.RequiredInt("id")}", a, ledgerFields, ct),
            ReadOnly: false, Destructive: true);

        (string, JsonObject)[] costCenterFields =
        [
            ("description", Str("Naam van de kostenplaats, bijv. 'FOOTBALL - FootballPoule en Eredivisie Manager'.")),
            ("parentId", Int("ID van de bovenliggende kostenplaats (optioneel, voor subkostenplaatsen).")),
            ("active", Bool("Actief (standaard true)."))
        ];

        yield return new McpTool(
            "create_cost_center", "Kostenplaats aanmaken",
            "Maakt een kostenplaats aan, bijvoorbeeld per project. Kostenplaatsen kun je daarna op boekingsregels " +
            "(costCenterId) en factuurregels gebruiken.",
            Object([.. costCenterFields, DryRunParam], "description"),
            (a, ct) => SendAsync(api, HttpMethod.Post, "/v1/costcenter", a, costCenterFields, ct),
            ReadOnly: false);

        yield return new McpTool(
            "update_cost_center", "Kostenplaats wijzigen",
            "Wijzigt naam, bovenliggende kostenplaats of actief/inactief van een kostenplaats.",
            Object([("id", Int("ID van de kostenplaats.")), .. costCenterFields, DryRunParam], "id"),
            (a, ct) => SendAsync(api, HttpMethod.Patch, $"/v1/costcenter/{a.RequiredInt("id")}", a, costCenterFields, ct),
            ReadOnly: false, Destructive: true);
    }

    /// <summary>Builds the body from whitelisted top-level fields only, then sends it (or returns it in dry-run mode).</summary>
    private static async Task<string> SendAsync(
        EBoekhoudenClient api, HttpMethod method, string path, ToolArgs a,
        IEnumerable<(string Name, JsonObject Schema)> allowed, CancellationToken ct)
    {
        var body = new JsonObject();
        foreach (var (name, _) in allowed)
        {
            if (a.Raw[name] is { } value) body[name] = value.DeepClone();
        }

        if (body.Count == 0) throw new ToolInputException("Er zijn geen velden opgegeven om te versturen.");
        if (a.Bool("dryRun") == true) return ToolText.DryRun(method.Method, path, body);

        var result = method == HttpMethod.Patch
            ? await api.PatchAsync(path, body, ct)
            : await api.PostAsync(path, body, ct);
        return "Gelukt.\n" + ToolText.Format(result);
    }
}
