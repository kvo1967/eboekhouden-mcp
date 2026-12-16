using System.Text.Json;
using System.Text.Json.Nodes;
using EBoekhouden.Mcp.Mcp;

namespace EBoekhouden.Mcp.Tools;

/// <summary>
/// The e-Boekhouden mutation types ("mutatiesoort"), as the API numbers them.
/// The Dutch explanation shown to the model is <see cref="ToolText.MutationTypes"/>.
/// </summary>
internal static class MutationType
{
    public const int InvoiceReceived = 1;        // Factuur ontvangen (inkoop)
    public const int InvoiceSent = 2;            // Factuur verstuurd (verkoop)
    public const int InvoicePaymentReceived = 3; // Factuurbetaling ontvangen
    public const int InvoicePaymentSent = 4;     // Factuurbetaling verstuurd
    public const int MoneyReceived = 5;          // Geld ontvangen
    public const int MoneySpent = 6;             // Geld uitgegeven
    public const int Memorial = 7;               // Memoriaal

    /// <summary>All types, for the enum of a schema.</summary>
    public static readonly int[] All =
    [
        InvoiceReceived, InvoiceSent, InvoicePaymentReceived, InvoicePaymentSent, MoneyReceived, MoneySpent, Memorial
    ];
}

internal static class ToolText
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public const string MutationTypes =
        "Mutatiesoort: 1 = Factuur ontvangen (inkoop), 2 = Factuur verstuurd (verkoop), " +
        "3 = Factuurbetaling ontvangen, 4 = Factuurbetaling verstuurd, 5 = Geld ontvangen, " +
        "6 = Geld uitgegeven, 7 = Memoriaal.";

    public static readonly string[] VatCodes =
    [
        "HOOG_VERK_21", "LAAG_VERK_9", "VERL_VERK", "VERL_VERK_L9", "AFW_VERK", "BU_EU_VERK", "BI_EU_VERK",
        "BI_EU_VERK_D", "AFST_VERK", "HOOG_INK_21", "LAAG_INK_9", "VERL_INK", "AFW", "BU_EU_INK", "BI_EU_INK", "GEEN"
    ];

    public const string VatCodeHelp =
        "BTW-code. Verkoop: HOOG_VERK_21 (21%), LAAG_VERK_9 (9%), VERL_VERK (verlegd 21%), VERL_VERK_L9 (verlegd 9%), " +
        "AFW_VERK (afwijkend, met vatAmount), BU_EU_VERK (buiten EU 0%), BI_EU_VERK (binnen EU), BI_EU_VERK_D (binnen EU diensten), " +
        "AFST_VERK (afstandsverkopen). Inkoop: HOOG_INK_21 (21%), LAAG_INK_9 (9%), VERL_INK (verlegd), AFW (afwijkend, met vatAmount), " +
        "BU_EU_INK (buiten EU), BI_EU_INK (binnen EU). GEEN = geen btw.";

    /// <summary>
    /// Formats an API response for the model. For list responses it adds a header with the range shown.
    /// Pass <paramref name="paging"/> (the tool arguments holding limit/offset) for endpoints that page:
    /// the API's "count" is the number of items on this page, not the total, so whether more results exist
    /// is derived from a full page (items == limit).
    /// </summary>
    public static string Format(JsonNode? node, ToolArgs? paging = null)
    {
        if (node is null) return "OK (geen inhoud teruggegeven).";

        if (node is JsonObject obj && obj["items"] is JsonArray items)
        {
            var start = paging?.Int("offset") ?? 0;
            var limit = paging?.Int("limit") ?? Schema.DefaultLimit;
            var shown = items.Count;

            string header;
            if (shown == 0)
                header = start == 0 ? "Geen resultaten." : $"Geen resultaten vanaf offset {start}.";
            else if (paging is null)
                header = $"{shown} resultaten.";
            else if (shown >= limit)
                header = $"Resultaten {start + 1}-{start + shown}. Er kunnen meer resultaten zijn (de API meldt geen totaal): " +
                         $"gebruik offset={start + shown} voor de volgende pagina.";
            else
                header = $"Resultaten {start + 1}-{start + shown}. Dit is de laatste pagina.";

            return header + "\n" + items.ToJsonString(Indented);
        }

        return node.ToJsonString(Indented);
    }

    public static string DryRun(string method, string path, JsonNode body) =>
        $"DRY RUN: er is niets naar e-Boekhouden verstuurd.\nDit zou worden verstuurd: {method} {path}\n{body.ToJsonString(Indented)}";
}
