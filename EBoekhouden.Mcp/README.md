# e-Boekhouden MCP server

MCP server (stdio) voor de [e-Boekhouden REST API v1](https://api.e-boekhouden.nl/scalar/), in C# / .NET 8.
Geen externe NuGet-packages: alleen de .NET BCL (`HttpClient`, `System.Text.Json`) en een kleine eigen MCP-laag.

## Tools

**Lezen (altijd beschikbaar)**

| Tool | Wat |
|---|---|
| `list_administrations` | Eigen (en gekoppelde) administraties. Alleen voor accountantsaccounts |
| `list_ledgers`, `get_ledger` | Grootboekrekeningen zoeken / ophalen (op code of categorie) |
| `get_ledger_balance` | Saldo op datum, of mutatie over een periode (`from` + `to`) |
| `list_relations`, `get_relation` | Klanten/leveranciers, o.a. zoeken op deel van de naam |
| `list_mutations`, `get_mutation` | Boekingen, filter op soort, datumbereik, factuurnummer, omschrijving |
| `list_outstanding_invoices` | Openstaande debiteuren (`D`) of crediteuren (`C`) |
| `list_invoices`, `get_invoice` | Verkoopfacturen uit de factuurmodule (met PDF-link) |
| `list_products`, `list_cost_centers` | Artikelen, kostenplaatsen |
| `list_templates` | Factuursjablonen, e-mailsjablonen, eenheden |
| `totals_by_relation` | Kosten per crediteur of omzet per debiteur over een periode, hoog→laag, excl./incl. btw |
| `ledger_breakdown` | Per grootboekrekening wat erop staat, per relatie, met controle tegen het saldo |

**Schrijven (alleen met `EBOEKHOUDEN_ALLOW_WRITES=true`)**

| Tool | Wat |
|---|---|
| `create_relation`, `update_relation` | Relatie aanmaken / wijzigen |
| `create_mutation` | Boeking maken (inkoopfactuur, verkoopfactuur, betaling, memoriaal) |
| `create_invoice` | Verkoopfactuur maken (optioneel direct boeken; wordt **niet** gemaild) |
| `create_ledger`, `update_ledger` | Grootboekrekening aanmaken / wijzigen (code, naam, categorie, groep) |
| `create_cost_center`, `update_cost_center` | Kostenplaats aanmaken / wijzigen (ook subkostenplaatsen, actief/inactief) |

Niet mogelijk via de API: boekingen wijzigen of verwijderen, en groepen (rubrieken) aanmaken. Overboeken gaat met memoriaal (`create_mutation` soort 7).

Alle schrijftools hebben `dryRun: true`: dan krijg je de exacte request body terug zonder dat er iets wordt verstuurd.
Velden die niet in het schema staan worden uit de body gefilterd.

## 1. API-token aanmaken

De server logt in met een API-token van jouw administratie. Dat token maak je één keer aan in e-Boekhouden zelf.

1. Log in op e-Boekhouden en ga naar **Beheer → Inrichting → Koppelingen**.
2. Kies **e-Boekhouden API** en klik op **Toevoegen**.
   Let op: kies de *e-Boekhouden API* (REST), niet *API/SOAP (oud)*. Een SOAP-token werkt niet met deze server.
3. Kopieer het token direct en bewaar het op een veilige plek (bijvoorbeeld een wachtwoordmanager).
   Het token wordt maar één keer getoond. Ben je het kwijt, dan maak je een nieuw token aan.

Goed om te weten:

- Het token geeft toegang tot je hele administratie. Behandel het als een wachtwoord en zet het niet in git.
- De server gebruikt het token alleen om een kortlevende sessie te starten (zie [Hoe het werkt](#hoe-het-werkt)).
  Het token zelf wordt dus niet bij elke aanvraag meegestuurd.
- Het token staat straks als omgevingsvariabele in de configuratie van je MCP-client (stap 3), niet in de code.

## 2. Bouwen

Je bouwt de server één keer en zet het resultaat in een vaste map. Je MCP-client start het programma daarna vanuit die map.

**Vooraf:** je hebt een .NET SDK nodig, versie 8 of nieuwer. Controleer dat met:

```bash
dotnet --version
```

Geeft dit een foutmelding of een versie lager dan 8, installeer dan eerst de SDK via <https://dotnet.microsoft.com/download>.

**Bouwen en publiceren (Linux/macOS):**

```bash
cd src
dotnet publish -c Release -o ~/tools/eboekhouden-mcp
```

**Windows (PowerShell):**

```powershell
cd src
dotnet publish -c Release -o C:\tools\eboekhouden-mcp
```

Wat dit doet:

- `-c Release` bouwt de geoptimaliseerde versie.
- `-o <map>` bepaalt waar het resultaat komt. Je mag een andere map kiezen; gebruik dan in stap 3 hetzelfde pad.
- In die map ontstaat het uitvoerbare bestand `eboekhouden-mcp` (Windows: `eboekhouden-mcp.exe`) met ernaast
  `eboekhouden-mcp.dll`. Laat die bestanden bij elkaar staan.

Het programma heeft op de computer waar het draait een .NET-runtime nodig (versie 8 of nieuwer). Op de computer
waar je net gebouwd hebt is dat al zo, want de SDK bevat de runtime.

Na een wijziging in de code voer je hetzelfde commando opnieuw uit en herstart je je MCP-client. Sluit de client
eerst af als het publiceren mislukt omdat het bestand in gebruik is.

**Optioneel: testen.** Het publiceren heeft ook een build in `src/bin/Release/net8.0/` gemaakt. Daarmee kun je
de end-to-end test draaien (vanuit de projectmap, vereist `python3`). De test gebruikt een nep-API en raakt je
echte administratie niet:

```bash
python3 tests/e2e_test.py src/bin/Release/net8.0/eboekhouden-mcp.dll
```

Elke controle geeft `PASS` of `FAIL`; onderaan staat het aantal fouten.

## 3. Configuratie

De server heeft geen configuratiebestand. Alle instellingen zijn omgevingsvariabelen die je in de configuratie
van je MCP-client zet. De client geeft ze door als hij de server start.

| Variabele | Verplicht | Standaard | Betekenis |
|---|---|---|---|
| `EBOEKHOUDEN_API_TOKEN` | ja | | Je API-token |
| `EBOEKHOUDEN_ALLOW_WRITES` | nee | `false` | `true` = schrijftools aanzetten |
| `EBOEKHOUDEN_SOURCE` | nee | `KavanoMcp` | Naam van je koppeling (zichtbaar voor e-Boekhouden support) |
| `EBOEKHOUDEN_BASE_URL` | nee | `https://api.e-boekhouden.nl` | Alleen voor testen |

Toelichting per variabele:

- **`EBOEKHOUDEN_API_TOKEN`**: het token uit stap 1. Zonder token stopt de server meteen met een melding.
- **`EBOEKHOUDEN_ALLOW_WRITES`**: staat dit niet op `true`, dan bestaan de schrijftools voor het model helemaal niet.
  Het model kan dan alleen lezen. Alleen de waarde `true` zet schrijven aan (hoofdletters maken niet uit).
- **`EBOEKHOUDEN_SOURCE`**: een vrije naam voor je koppeling. Die gaat mee bij het inloggen, zodat e-Boekhouden
  support kan zien welke koppeling een aanvraag deed. Je hoeft dit niet te wijzigen.
- **`EBOEKHOUDEN_BASE_URL`**: laat dit weg. Het is bedoeld voor de test met de nep-API.

### Claude Code (Ubuntu)

```bash
claude mcp add eboekhouden --scope user \
  -e EBOEKHOUDEN_API_TOKEN=xxxxx \
  -- ~/tools/eboekhouden-mcp/eboekhouden-mcp
```

Wat dit doet:

- `eboekhouden` is de naam waaronder de server in Claude Code verschijnt.
- `--scope user` maakt de server beschikbaar in al je projecten, niet alleen in de huidige map.
- `-e NAAM=waarde` zet een omgevingsvariabele. Vervang `xxxxx` door je token. Herhaal `-e` voor meer variabelen.
- Alles na `--` is het commando waarmee de server wordt gestart: het pad uit stap 2.

Controleer daarna met `claude mcp list` of de server verbonden is. Binnen Claude Code toont `/mcp` de server
en zijn tools.

### Claude Desktop (Windows) — `claude_desktop_config.json`

Open het bestand via **Instellingen → Ontwikkelaar → Config bewerken** in Claude Desktop. Het staat in
`%APPDATA%\Claude\claude_desktop_config.json`. Voeg het blok `eboekhouden` toe onder `mcpServers`:

```json
{
  "mcpServers": {
    "eboekhouden": {
      "command": "C:\\tools\\eboekhouden-mcp\\eboekhouden-mcp.exe",
      "env": {
        "EBOEKHOUDEN_API_TOKEN": "xxxxx",
        "EBOEKHOUDEN_ALLOW_WRITES": "false"
      }
    }
  }
}
```

Let op:

- `command` is het volledige pad naar het `.exe`-bestand uit stap 2. In JSON schrijf je elke backslash dubbel (`\\`).
- Staan er al andere servers in `mcpServers`, voeg dan alleen het blok `eboekhouden` toe en let op de komma's.
- Sluit Claude Desktop daarna volledig af (ook in het systeemvak) en start het opnieuw. De configuratie wordt
  alleen bij het opstarten gelezen.

## 4. Controleren of het werkt

Stel in je MCP-client een eenvoudige leesvraag, bijvoorbeeld: *"Toon mijn grootboekrekeningen in e-Boekhouden."*
Het model hoort dan `list_ledgers` aan te roepen en je rekeningschema terug te geven.

Gebruik hiervoor niet `list_administrations`. Dat overzicht geeft e-Boekhouden alleen aan accountantsaccounts;
met een token van een gewone administratie krijg je `EP_001 This endpoint is only available to accountants`.
Een token hoort altijd bij één administratie: die waarin je het hebt aangemaakt.

Werkt het niet, dan zijn er twee plekken om te kijken:

- **De log van de server.** Opstartmeldingen gaan naar stderr, met het voorvoegsel `[eboekhouden-mcp]`.
  Je MCP-client bewaart of toont die uitvoer.
- **Het antwoord van de tool.** Fouten tijdens een aanroep (inloggen, verbinding, validatie) komen terug als
  tool-fout in het gesprek. De server logt pas in bij de eerste tool-aanroep, dus een fout token merk je daar.

| Melding | Waar | Oorzaak en oplossing |
|---|---|---|
| `Gestart met 16 tools (schrijven uit)` | log | Alles in orde, alleen lezen. Met schrijven aan zijn het 24 tools. |
| `EBOEKHOUDEN_API_TOKEN is niet ingesteld` | log | De variabele ontbreekt of is leeg in de configuratie van je client (stap 3). |
| `Inloggen bij e-Boekhouden mislukt (HTTP 401)` | tool | Het token is onjuist, verlopen of van het verkeerde type (SOAP). Maak een nieuw token aan (stap 1). |
| `EP_001 This endpoint is only available to accountants` | tool | Je vroeg om het overzicht van administraties zonder accountantsaccount. Token en server werken wel; gebruik een andere tool. |
| `Kon e-Boekhouden niet bereiken` | tool | Geen verbinding met `api.e-boekhouden.nl`. Controleer je internetverbinding of proxy. |
| De server start niet of verschijnt niet | client | Het pad in de configuratie klopt niet, of er is geen .NET-runtime (versie 8+) geïnstalleerd. |

## 5. Schrijven aanzetten

Begin met schrijven uit. Zet het pas aan als de leestools doen wat je verwacht.

1. Zet `EBOEKHOUDEN_ALLOW_WRITES` op `true`.
   - Claude Desktop: pas de waarde aan in `claude_desktop_config.json` en herstart de app.
   - Claude Code: verwijder de server met `claude mcp remove eboekhouden` en voeg hem opnieuw toe met een extra
     `-e EBOEKHOUDEN_ALLOW_WRITES=true`.
2. Controleer dat er nu 24 tools zijn in plaats van 16.
3. Laat het model elke schrijfactie eerst met `dryRun: true` uitvoeren. Je krijgt dan de exacte request body te
   zien, zonder dat er iets naar e-Boekhouden gaat. Pas na jouw akkoord volgt de echte aanroep.

Een boeking of factuur die eenmaal is aangemaakt, kun je met deze server niet verwijderen of terugdraaien.
Corrigeren doe je in e-Boekhouden zelf.

## Hoe het werkt

- **Auth**: `POST /v1/session` met `{ accessToken, source }` geeft een kortlevend sessietoken. Dat gaat als kale
  `Authorization`-header mee (zonder `Bearer`). Het token wordt gecachet tot vlak voor `expiresIn`; bij een `401`
  wordt eenmalig een nieuwe sessie gestart en de request herhaald. Bij afsluiten wordt de sessie ingetrokken.
- **Filters**: e-Boekhouden gebruikt `veld[operator]=waarde`. De API past per parameter maar één
  filter toe, dus `dateFrom` en `dateTo` samen worden `date[range]=van,tot`; alleen `dateFrom` wordt `date[gte]`,
  alleen `dateTo` wordt `date[lte]`. `...Contains` wordt `veld[like]=%waarde%`.
- **Paginering**: `limit` (1–2000, standaard 100) en `offset`. De API meldt geen totaal: het veld `count` in een
  antwoord is het aantal resultaten op de pagina. Een volle pagina (evenveel resultaten als `limit`) krijgt daarom
  de hint dat er meer kan zijn, met de volgende offset; een kortere pagina is de laatste.
- **Fouten**: API-fouten komen terug als tool-fout met HTTP-status, foutcode (bijv. `MUT_005 Period is closed`)
  en per veld de validatiefouten, zodat het model zelf kan corrigeren.

## Projectstructuur

```
src/
  Program.cs                 configuratie + opstarten
  Mcp/McpServer.cs           MCP over stdio (initialize, ping, tools/list, tools/call)
  Mcp/McpTool.cs, Schema.cs  tooldefinitie, argumenten, JSON Schema-helpers
  Api/EBoekhoudenClient.cs   HTTP-client, sessiebeheer, query-filters, foutafhandeling
  Tools/ReadTools.cs         leestools
  Tools/ReportTools.cs       rapporttools (tellen server-side veel API-calls op)
  Tools/WriteTools.cs        schrijftools (met dryRun)
tests/e2e_test.py            end-to-end test met een nep-API (python3, geen dependencies)
```

Testen: `python3 tests/e2e_test.py src/bin/Release/net8.0/eboekhouden-mcp.dll`

### Naar de officiële MCP C# SDK

De eigen MCP-laag is bewust klein gehouden (±200 regels). Wil je de officiële SDK (`ModelContextProtocol` op NuGet),
dan vervang je alleen `McpServer.cs`: elke `McpTool` heeft al naam, beschrijving, JSON Schema en een async handler,
die je via `McpServerTool.Create(...)` of `[McpServerTool]`-methodes kunt registreren. De API-client en tools blijven gelijk.

## Niet (nog) ondersteund

Leden (`/v1/member`), artikel-/kostenplaats-/grootboekbeheer (aanmaken/wijzigen/verwijderen) en het mailen van facturen.
De API-client kan dit wel; het is een kwestie van een tool toevoegen.

## Licentie

[MIT](../LICENSE)
