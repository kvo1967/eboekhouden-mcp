# e-Boekhouden MCP server

*English version: [README.en.md](README.en.md)*

MCP server (stdio) voor de [e-Boekhouden REST API v1](https://api.e-boekhouden.nl/scalar/), in C# / .NET 8.
Geen externe NuGet-packages: alleen de .NET BCL (`HttpClient`, `System.Text.Json`) en een kleine eigen MCP-laag.

Met deze server kan een AI-assistent zoals Claude je boekhouding in e-Boekhouden lezen en, als je dat aanzet,
boekingen, facturen en relaties aanmaken. Dit is een onofficieel project en is niet verbonden aan e-Boekhouden.nl.

**Direct beginnen?** Ga naar [Aan de slag](#aan-de-slag): van een lege computer naar een werkende koppeling in
Claude Desktop in zes stappen.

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

## Aan de slag

De stappen hieronder brengen je van niets naar een werkende koppeling. Reken op ongeveer een kwartier.

| Stap | Wat | Waar |
|---|---|---|
| [1](#stap-1-wat-je-nodig-hebt) | Controleren wat je nodig hebt | je computer |
| [2](#stap-2-api-token-aanmaken-in-e-boekhouden) | API-token aanmaken | e-Boekhouden |
| [3](#stap-3-de-code-ophalen) | De code ophalen | terminal |
| [4](#stap-4-bouwen-en-installeren) | Bouwen en installeren | terminal |
| [5](#stap-5-registreren-in-claude-desktop) | Registreren in Claude Desktop (of Claude Code) | Claude |
| [6](#stap-6-controleren-of-het-werkt) | Controleren of het werkt | Claude |

Daarna optioneel: [schrijven aanzetten](#schrijven-aanzetten).

### Stap 1: wat je nodig hebt

- **Een e-Boekhouden-account** waarmee je bij **Beheer** kunt, want daar maak je het API-token aan.
- **Git**, om de code op te halen. Controleer met `git --version`. Geen Git? Download dan de code als zip (zie stap 3).
- **.NET SDK 8 of nieuwer**, om te bouwen. Controleer met:

  ```bash
  dotnet --version
  ```

  Geeft dit een foutmelding of een versie lager dan 8, installeer dan de SDK via <https://dotnet.microsoft.com/download>
  en open daarna een nieuw terminalvenster.
- **Een MCP-client.** Deze handleiding gebruikt [Claude Desktop](https://claude.ai/download) (Windows of macOS).
  [Claude Code](#alternatief-claude-code) werkt ook, net als elke andere client die MCP over stdio ondersteunt.
- Optioneel: **Python 3**, alleen voor de end-to-end test.

### Stap 2: API-token aanmaken in e-Boekhouden

De server logt in met een API-token van jouw administratie. Dat token maak je één keer aan in e-Boekhouden zelf.

1. Log in op <https://www.e-boekhouden.nl> en ga naar **Beheer → Inrichting → Koppelingen**.
2. Kies **e-Boekhouden API** en klik op **Toevoegen**.
   Let op: kies de *e-Boekhouden API* (REST), niet *API/SOAP (oud)*. Een SOAP-token werkt niet met deze server.
3. Kopieer het token direct en bewaar het op een veilige plek (bijvoorbeeld een wachtwoordmanager).
   Het token wordt maar één keer getoond. Ben je het kwijt, dan maak je een nieuw token aan.

Goed om te weten:

- Het token geeft toegang tot je hele administratie. Behandel het als een wachtwoord en zet het niet in git.
- Een token hoort bij één administratie: die waarin je het hebt aangemaakt.
- De server gebruikt het token alleen om een kortlevende sessie te starten (zie [Hoe het werkt](#hoe-het-werkt)).
  Het token zelf wordt dus niet bij elke aanvraag meegestuurd.
- Het token komt straks als omgevingsvariabele in de configuratie van je MCP-client (stap 5), niet in de code.

### Stap 3: de code ophalen

```bash
git clone https://github.com/kvo1967/eboekhouden-mcp.git
cd eboekhouden-mcp
```

Zonder Git: kies op de GitHub-pagina **Code → Download ZIP**, pak het bestand uit en open een terminal in de
uitgepakte map.

Alle commando's hierna voer je uit vanuit deze map (de map waarin deze `README.md` staat).

### Stap 4: bouwen en installeren

Je bouwt de server één keer en zet het resultaat in een vaste map. Je MCP-client start het programma daarna vanuit die map.

**Windows (PowerShell):**

```powershell
dotnet publish EBoekhouden.Mcp/src -c Release -o C:\tools\eboekhouden-mcp
```

**macOS / Linux:**

```bash
dotnet publish EBoekhouden.Mcp/src -c Release -o ~/tools/eboekhouden-mcp
```

Wat dit doet:

- `-c Release` bouwt de geoptimaliseerde versie.
- `-o <map>` bepaalt waar het resultaat komt. Je mag een andere map kiezen; gebruik dan in stap 5 hetzelfde pad.
- In die map ontstaat het uitvoerbare bestand `eboekhouden-mcp` (Windows: `eboekhouden-mcp.exe`) met ernaast
  `eboekhouden-mcp.dll`. Laat die bestanden bij elkaar staan.

Het programma heeft op de computer waar het draait een .NET-runtime nodig (versie 8 of nieuwer). Op de computer
waar je net gebouwd hebt is dat al zo, want de SDK bevat de runtime.

**Snelle controle (optioneel).** Je kunt de server los van een client starten en één MCP-bericht sturen. Hiervoor
is geen echt token nodig, want de server logt pas in bij de eerste tool-aanroep.

Windows (PowerShell):

```powershell
$env:EBOEKHOUDEN_API_TOKEN = "test"
'{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"0"}}}' | C:\tools\eboekhouden-mcp\eboekhouden-mcp.exe
```

macOS / Linux:

```bash
echo '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"0"}}}' \
  | EBOEKHOUDEN_API_TOKEN=test ~/tools/eboekhouden-mcp/eboekhouden-mcp
```

Je hoort de regel `[eboekhouden-mcp] Gestart met 16 tools (schrijven uit)` te zien, gevolgd door een JSON-antwoord
met `"serverInfo":{"name":"eboekhouden",...}`. Daarna stopt het programma vanzelf.

**End-to-end test (optioneel).** Het publiceren heeft ook een build in `EBoekhouden.Mcp/src/bin/Release/net8.0/`
gemaakt. Daarmee kun je de volledige test draaien (vereist `python3`). De test gebruikt een nep-API en raakt je
echte administratie niet:

```bash
python3 EBoekhouden.Mcp/tests/e2e_test.py EBoekhouden.Mcp/src/bin/Release/net8.0/eboekhouden-mcp.dll
```

Elke controle geeft `PASS` of `FAIL`; onderaan staat het aantal fouten.

### Stap 5: registreren in Claude Desktop

Claude Desktop leest bij het opstarten een JSON-bestand met de MCP-servers die het moet starten. Daar voeg je
deze server aan toe.

1. Open Claude Desktop en ga naar **Instellingen → Ontwikkelaar** (*Settings → Developer*).
2. Klik op **Config bewerken** (*Edit Config*). Er opent een map met het bestand `claude_desktop_config.json`;
   bestaat het nog niet, dan wordt het aangemaakt. Open het in een teksteditor.
   Het bestand staat normaal hier:
   - Windows: `%APPDATA%\Claude\claude_desktop_config.json`
   - macOS: `~/Library/Application Support/Claude/claude_desktop_config.json`
3. Voeg het blok `eboekhouden` toe onder `mcpServers` en vervang `xxxxx` door je token uit stap 2.

   Windows:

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

   macOS (vervang `jouwnaam` door je gebruikersnaam):

   ```json
   {
     "mcpServers": {
       "eboekhouden": {
         "command": "/Users/jouwnaam/tools/eboekhouden-mcp/eboekhouden-mcp",
         "env": {
           "EBOEKHOUDEN_API_TOKEN": "xxxxx",
           "EBOEKHOUDEN_ALLOW_WRITES": "false"
         }
       }
     }
   }
   ```

4. Sla het bestand op en sluit Claude Desktop **volledig** af: op Windows ook via het pictogram in het systeemvak
   (rechtsklik → afsluiten), op macOS met Cmd+Q. Alleen het venster sluiten is niet genoeg, want de configuratie
   wordt alleen bij het opstarten gelezen.
5. Start Claude Desktop opnieuw. Onder **Instellingen → Ontwikkelaar** staat nu `eboekhouden` met de status
   *running*. Staat er een foutmelding, kijk dan bij [Problemen oplossen](#problemen-oplossen).

Let op:

- `command` is het volledige pad naar het uitvoerbare bestand uit stap 4. Een `~` werkt hier niet.
- In JSON schrijf je elke backslash dubbel (`\\`).
- Staan er al andere servers in `mcpServers`, voeg dan alleen het blok `eboekhouden` toe en let op de komma's.
  Een JSON-fout in dit bestand zorgt ervoor dat geen enkele server start.
- Het token staat leesbaar in dit bestand. Deel het bestand dus niet en zet het niet in git.

#### Alternatief: Claude Code

In Claude Code registreer je de server met één commando.

macOS / Linux:

```bash
claude mcp add eboekhouden --scope user \
  -e EBOEKHOUDEN_API_TOKEN=xxxxx \
  -- ~/tools/eboekhouden-mcp/eboekhouden-mcp
```

Windows (PowerShell):

```powershell
claude mcp add eboekhouden --scope user -e EBOEKHOUDEN_API_TOKEN=xxxxx -- C:\tools\eboekhouden-mcp\eboekhouden-mcp.exe
```

Wat dit doet:

- `eboekhouden` is de naam waaronder de server in Claude Code verschijnt.
- `--scope user` maakt de server beschikbaar in al je projecten, niet alleen in de huidige map.
- `-e NAAM=waarde` zet een omgevingsvariabele. Vervang `xxxxx` door je token. Herhaal `-e` voor meer variabelen.
- Alles na `--` is het commando waarmee de server wordt gestart: het pad uit stap 4.

Controleer daarna met `claude mcp list` of de server verbonden is. Binnen Claude Code toont `/mcp` de server
en zijn tools.

### Stap 6: controleren of het werkt

Begin een nieuw gesprek en stel een eenvoudige leesvraag, bijvoorbeeld: *"Toon mijn grootboekrekeningen in e-Boekhouden."*
Claude vraagt de eerste keer toestemming om de tool te gebruiken, roept dan `list_ledgers` aan en geeft je
rekeningschema terug. Zie je je eigen grootboekrekeningen, dan werkt alles: token, server en registratie.

Gebruik hiervoor niet `list_administrations`. Dat overzicht geeft e-Boekhouden alleen aan accountantsaccounts;
met een token van een gewone administratie krijg je `EP_001 This endpoint is only available to accountants`.

Andere vragen om mee te beginnen:

- *"Welke verkoopfacturen staan nog open?"*
- *"Wat waren mijn kosten per leverancier in het derde kwartaal?"*
- *"Wat staat er dit jaar op grootboekrekening 4000?"*

## Schrijven aanzetten

Begin met schrijven uit. Zet het pas aan als de leestools doen wat je verwacht.

1. Zet `EBOEKHOUDEN_ALLOW_WRITES` op `true`.
   - Claude Desktop: pas de waarde aan in `claude_desktop_config.json` en herstart de app volledig.
   - Claude Code: verwijder de server met `claude mcp remove eboekhouden` en voeg hem opnieuw toe met een extra
     `-e EBOEKHOUDEN_ALLOW_WRITES=true`.
2. Controleer dat er nu 24 tools zijn in plaats van 16.
3. Laat het model elke schrijfactie eerst met `dryRun: true` uitvoeren. Je krijgt dan de exacte request body te
   zien, zonder dat er iets naar e-Boekhouden gaat. Pas na jouw akkoord volgt de echte aanroep.

Een boeking of factuur die eenmaal is aangemaakt, kun je met deze server niet verwijderen of terugdraaien.
Corrigeren doe je in e-Boekhouden zelf.

## Configuratie

De server heeft geen configuratiebestand. Alle instellingen zijn omgevingsvariabelen die je in de configuratie
van je MCP-client zet (stap 5). De client geeft ze door als hij de server start.

| Variabele | Verplicht | Standaard | Betekenis |
|---|---|---|---|
| `EBOEKHOUDEN_API_TOKEN` | ja | | Je API-token |
| `EBOEKHOUDEN_ALLOW_WRITES` | nee | `false` | `true` = schrijftools aanzetten |
| `EBOEKHOUDEN_SOURCE` | nee | `eboekhouden-mcp` | Naam van je koppeling (zichtbaar voor e-Boekhouden support) |
| `EBOEKHOUDEN_BASE_URL` | nee | `https://api.e-boekhouden.nl` | Alleen voor testen |

Toelichting per variabele:

- **`EBOEKHOUDEN_API_TOKEN`**: het token uit stap 2. Zonder token stopt de server meteen met een melding.
- **`EBOEKHOUDEN_ALLOW_WRITES`**: staat dit niet op `true`, dan bestaan de schrijftools voor het model helemaal niet.
  Het model kan dan alleen lezen. Alleen de waarde `true` zet schrijven aan (hoofdletters maken niet uit).
- **`EBOEKHOUDEN_SOURCE`**: een vrije naam voor je koppeling. Die gaat mee bij het inloggen, zodat e-Boekhouden
  support kan zien welke koppeling een aanvraag deed. Je hoeft dit niet te wijzigen.
- **`EBOEKHOUDEN_BASE_URL`**: laat dit weg. Het is bedoeld voor de test met de nep-API.

## Problemen oplossen

Er zijn twee plekken om te kijken:

- **De log van de server.** Opstartmeldingen gaan naar stderr, met het voorvoegsel `[eboekhouden-mcp]`.
  Claude Desktop bewaart die in `mcp-server-eboekhouden.log`:
  - Windows: `%APPDATA%\Claude\logs\`
  - macOS: `~/Library/Logs/Claude/`

  In Claude Code zie je de status met `claude mcp list` en `/mcp`.
- **Het antwoord van de tool.** Fouten tijdens een aanroep (inloggen, verbinding, validatie) komen terug als
  tool-fout in het gesprek. De server logt pas in bij de eerste tool-aanroep, dus een fout token merk je daar.

| Melding | Waar | Oorzaak en oplossing |
|---|---|---|
| `Gestart met 16 tools (schrijven uit)` | log | Alles in orde, alleen lezen. Met schrijven aan zijn het 24 tools. |
| `EBOEKHOUDEN_API_TOKEN is niet ingesteld` | log | De variabele ontbreekt of is leeg in de configuratie van je client (stap 5). |
| `Inloggen bij e-Boekhouden mislukt (HTTP 401)` | tool | Het token is onjuist, verlopen of van het verkeerde type (SOAP). Maak een nieuw token aan (stap 2). |
| `EP_001 This endpoint is only available to accountants` | tool | Je vroeg om het overzicht van administraties zonder accountantsaccount. Token en server werken wel; gebruik een andere tool. |
| `Kon e-Boekhouden niet bereiken` | tool | Geen verbinding met `api.e-boekhouden.nl`. Controleer je internetverbinding of proxy. |
| De server start niet of verschijnt niet | client | Het pad in de configuratie klopt niet, het JSON-bestand bevat een fout, of er is geen .NET-runtime (versie 8+) geïnstalleerd. Probeer de snelle controle uit stap 4. |
| Publiceren mislukt: bestand in gebruik | terminal | De server draait nog. Sluit je MCP-client volledig af en publiceer opnieuw. |

## Bijwerken

Haal de nieuwste code op, publiceer opnieuw naar dezelfde map en herstart je MCP-client:

```bash
git pull
dotnet publish EBoekhouden.Mcp/src -c Release -o ~/tools/eboekhouden-mcp
```

Op Windows gebruik je `-o C:\tools\eboekhouden-mcp`. Sluit de client eerst af, anders is het bestand in gebruik.
Hetzelfde doe je na een eigen wijziging in de code.

## Hoe het werkt

Nieuw met MCP, of wil je de code stap voor stap volgen? Lees [Hoe een MCP-server werkt, en hoe deze werkt](mcp-explained.nl.md).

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

Alles staat in de map `EBoekhouden.Mcp/`:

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

Testen: `python3 EBoekhouden.Mcp/tests/e2e_test.py EBoekhouden.Mcp/src/bin/Release/net8.0/eboekhouden-mcp.dll`

### Naar de officiële MCP C# SDK

De eigen MCP-laag is bewust klein gehouden (±200 regels). Wil je de officiële SDK (`ModelContextProtocol` op NuGet),
dan vervang je alleen `McpServer.cs`: elke `McpTool` heeft al naam, beschrijving, JSON Schema en een async handler,
die je via `McpServerTool.Create(...)` of `[McpServerTool]`-methodes kunt registreren. De API-client en tools blijven gelijk.

## Niet (nog) ondersteund

Leden (`/v1/member`), het verwijderen van artikelen, kostenplaatsen en grootboekrekeningen, het aanmaken of wijzigen
van artikelen, en het mailen van facturen.
De API-client kan dit wel; het is een kwestie van een tool toevoegen.

## Licentie

[MIT](LICENSE)
