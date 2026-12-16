# Hoe een MCP-server werkt, en hoe deze werkt

*English version: [mcp-explained.md](mcp-explained.md)*

Een MCP-server is een klein programma dat een AI-client (Claude Desktop, Claude Code) start en waarmee die client
via een vast berichtenprotocol praat, zodat het model functies kan aanroepen die het zelf niet heeft. Deze server
is die protocollus plus een verzameling functies die elk HTTP-aanroepen naar e-Boekhouden doen.

Het algemene deel hieronder is geschreven vanuit kennis van het protocol en is niet gecontroleerd tegen de huidige
specificatie; zie <https://modelcontextprotocol.io> voor de gezaghebbende tekst. Het deel over deze server is
herleid uit de broncode. Bestandsverwijzingen zijn relatief aan `EBoekhouden.Mcp/`, en regelnummers verwijzen naar
de code van commit `44ff2c9`.

## MCP in het algemeen

Er zijn drie partijen:

- **Host/client:** de app waarmee de gebruiker praat. Die start de servers uit zijn configuratie en houdt met elke
  server één verbinding open.
- **Server:** een programma dat mogelijkheden aanbiedt. De belangrijkste zijn *tools* (functies die het model mag
  aanroepen); het protocol kent ook *resources* en *prompts*.
- **Model:** het praat nooit rechtstreeks met de server. De client toont het model de lijst met tools, en als het
  model een tool wil gebruiken, doet de client de aanroep en geeft het resultaat terug.

De berichten zijn JSON-RPC 2.0: een request heeft een `id`, een `method` en `params`, en het antwoord draagt
hetzelfde `id` met een `result` of een `error`. Bij het stdio-transport start de client de server als kindproces,
schrijft één JSON-bericht per regel naar stdin van de server en leest de antwoorden van stdout. Stderr is vrij
voor logging.

Een sessie doorloopt deze stappen:

1. **`initialize`:** client en server spreken een protocolversie af, en de server meldt wat hij ondersteunt.
2. **`tools/list`:** de server geeft van elke tool de naam, de beschrijving en een JSON Schema van de argumenten.
   Aan de beschrijving en het schema ziet het model wanneer en hoe het de tool moet aanroepen.
3. **`tools/call`:** de client stuurt een toolnaam met argumenten; de server voert de tool uit en geeft inhoud
   terug (meestal tekst) met een `isError`-vlag.
4. **Afsluiten:** de client sluit stdin en de server stopt.

## Deze server

### Opstarten

`Program.cs` knoopt alles aan elkaar:

1. **Omgeving:** het leest de omgevingsvariabelen en stopt met exitcode 1 als het token ontbreekt
   (`src/Program.cs:6-17`).
2. **API-client:** het maakt één `EBoekhoudenClient` (`src/Program.cs:19`).
3. **Tools:** het verzamelt de lees- en rapporttools, en voegt de schrijftools alleen toe als
   `EBOEKHOUDEN_ALLOW_WRITES` op `true` staat (`src/Program.cs:21-22`). Met schrijven uit worden die tools nooit
   geregistreerd, dus de client kan ze niet opvragen of aanroepen.
4. **Draaien:** het geeft de lijst aan `McpServer.RunAsync` en trekt de API-sessie in zodra die terugkeert
   (`src/Program.cs:34-45`).

Bij het opstarten gaat er niets over het netwerk. De eerste keer inloggen bij e-Boekhouden gebeurt bij de eerste
tool-aanroep.

### De protocollaag (`src/Mcp/McpServer.cs`)

Deze klasse weet niets van boekhouden; ze krijgt alleen een lijst met `McpTool`-records.

- **Leeslus:** ze leest één regel per keer en parst die als JSON. Elk bericht gaat naar de threadpool, zodat een
  trage tool-aanroep een `ping` niet tegenhoudt (`McpServer.cs:61-89`). Als stdin sluit, wacht ze tot lopende
  aanroepen klaar zijn voordat ze terugkeert (`McpServer.cs:93-95`).
- **Routering:** alleen `initialize`, `ping`, `tools/list` en `tools/call` worden afgehandeld; elke andere methode
  krijgt "Method not found" (`McpServer.cs:123-130`). Berichten zonder `id` (notificaties) worden zonder antwoord
  genegeerd (`McpServer.cs:118-119`).
- **Versie afspreken:** ze herhaalt de versie die de client vraagt als dat een van de drie bekende is, en antwoordt
  anders met haar nieuwste (`McpServer.cs:21`, `152-155`). De enige mogelijkheid die ze meldt is een vaste lijst
  met tools (`McpServer.cs:160`).
- **Schrijven:** elk antwoord is één regel UTF-8, geschreven onder een lock, zodat gelijktijdige antwoorden nooit
  door elkaar lopen (`McpServer.cs:271-281`). Logging gaat alleen naar stderr (`McpServer.cs:286`), want al het
  andere op stdout zou de protocolstroom beschadigen.

### Wat een tool is

Een `McpTool` is een record met een naam, een Nederlandse titel en beschrijving, een JSON Schema, een asynchrone
handler die tekst teruggeeft, en twee vlaggen (`src/Mcp/McpTool.cs:18-25`). `tools/list` zet elk record om naar de
MCP-vorm en leidt de annotaties (`readOnlyHint`, `destructiveHint`) af uit de vlaggen (`McpServer.cs:176-195`).

De tools zijn ter plekke gedefinieerd. `list_ledgers` is bijvoorbeeld een schema plus een handler die een
querystring opbouwt, `GET /v1/ledger` aanroept en het antwoord opmaakt (`src/Tools/ReadTools.cs:25-39`).

### Eén tool-aanroep, van begin tot eind

Neem de vraag "toon mijn grootboekrekeningen":

1. Het model kiest `list_ledgers`; de client stuurt `tools/call` met die naam en de argumenten.
2. `CallToolAsync` zoekt de tool op naam op en voert de handler uit met de argumenten verpakt in `ToolArgs`
   (`McpServer.cs:212-219`).
3. `ToolArgs` leest de argumenten soepel: een getal dat als tekst is gestuurd wordt geaccepteerd, en een foute
   waarde geeft een `ToolInputException` met een Nederlandse melding (`src/Mcp/McpTool.cs:54-76`).
4. De handler roept de API-client aan, die eerst zorgt dat er een sessie is:
   - Hij stuurt het langlevende token naar `/v1/session` en bewaart het kortlevende sessietoken tot een minuut
     voordat het verloopt (`src/Api/EBoekhoudenClient.cs:92-107`).
   - Hij stuurt het sessietoken mee als kale `Authorization`-header (`EBoekhoudenClient.cs:65`).
   - Bij een 401 probeert hij het één keer opnieuw met een nieuwe sessie (`EBoekhoudenClient.cs:73`).
5. `ToolText.Format` maakt van het JSON-antwoord tekst, en de server verpakt die als één tekstblok met
   `isError: false` (`McpServer.cs:243-247`).

Fouten zijn bewust in tweeën gesplitst (`McpServer.cs:222-238`):

- **Fouten in de tool** (ongeldige invoer, een API-fout, geen verbinding, een timeout) komen terug als gewoon
  resultaat met `isError: true`. Het model kan de melding lezen en zijn aanroep verbeteren.
- **Protocolfouten** (een onbekende toolnaam, een ontbrekende naam) zijn JSON-RPC-fouten, die de client afhandelt
  en niet het model.

### Schrijven en rapporten

- **Schrijven:** alle acht schrijftools gaan door één `SendAsync`. Die bouwt de request body alleen op uit de
  toegestane velden van die tool, zodat onbekende argumenten en `dryRun` nooit bij de API komen. Met
  `dryRun: true` geeft hij de request terug die verstuurd zou worden, zonder iets te versturen
  (`src/Tools/WriteTools.cs:184-201`).
- **Rapporten:** `totals_by_relation` en `ledger_breakdown` tellen op binnen de server. Ze bladeren door
  `/v1/mutation` tot een pagina niet vol is (`src/Tools/ReportTools.cs:59-72`), halen elke mutatie op met hooguit
  vijf aanvragen tegelijk (`ReportTools.cs:18`, `107`) en geven één tabel terug. Het model krijgt één resultaat
  en hoeft niet zelf honderden aanroepen te doen.

## Beperkingen die uit de broncode blijken

- **Geen schemacontrole in de server:** het JSON Schema gaat naar de client, maar de server controleert de
  argumenten er niet tegen. Alleen de `ToolArgs`-accessors en de e-Boekhouden API zelf wijzen foute waarden af.
- **Annuleren wordt genegeerd:** omdat notificaties worden genegeerd, stopt een annuleerbericht van de client een
  lopende tool-aanroep niet; die loopt door tot hij klaar is of tot de HTTP-timeout van 60 seconden per aanvraag
  (`EBoekhoudenClient.cs:17`).
- **Alleen tools:** resources en prompts zijn niet geïmplementeerd.
