# Meteo ČR – plachtařská předpověď

Knihovna `Meteo.Core` (.NET 10) stáhne data modelů DWD ICON, převzorkuje je na mřížku 5 × 5 km nad ČR (UTM 33N)
a vyrobí **vektorové** vrstvy (polygony izoploch, šipky větru) pro denní hodiny (výchozí 08–19 místního času) na 5 dní.
`Meteo.Viewer` je WPF prohlížeč, `Meteo.Api` + `Meteo.Web` je webová aplikace (React, MUI, MapLibre) se stejnými vrstvami.

## Struktura

| Projekt | Obsah |
|---|---|
| `src/Meteo.Core` | DLL: GRIB2 dekodér (simple packing + CCSDS/AEC), DWD klient, převzorkování, interpolace větru, izoplochy, styly, cache, GeoJSON, `ForecastService` |
| `src/Meteo.Viewer` | WPF: mapa (zoom/posun), výběr dne, hodiny a vrstvy, legenda, hodnota pod kurzorem, export |
| `src/Meteo.Api` | ASP.NET Core API (CQRS: dotazy/příkazy v `Forecast/`), aktualizace předpovědi na pozadí, servíruje klienta z `wwwroot` |
| `src/Meteo.Web` | React + TypeScript + MUI + MapLibre GL (Vite): vše vektorově z GeoJSON, šipky větru jako čáry, symboly oblaků z SVG |
| `tools/Meteo.GeoPrep` | Jednorázová příprava reliéfu a hranic → `src/Meteo.Core/Resources/*.geojson` (vložené do DLL) |
| `tests/Meteo.Core.Tests` | xUnit testy (vč. reálných vzorků GRIB z DWD) |
| `tests/Meteo.Api.Tests` | xUnit testy API (katalog vrstev, dispatcher, endpointy) |

## Spuštění

```
dotnet test
dotnet run --project src/Meteo.Viewer       # pak „Aktualizovat předpověď“
dotnet run --project tools/Meteo.GeoPrep    # jen při změně reliéfu/hranic (stáhne ~100 MB DEM)
```

## Web

```
dotnet run --project src/Meteo.Api          # API na http://localhost:5180 (Development: bez automatické aktualizace)
cd src/Meteo.Web && npm install && npm run dev   # klient na http://localhost:5173, /api se přeposílá na 5180
dotnet publish src/Meteo.Api -c Release     # sestaví i klienta (npm run build → wwwroot); -p:SkipClientBuild=true přeskočí
```

Nasazení na Linux: tag `vX.Y.Z` → GitHub Actions sestaví self-contained `linux-arm64` a vydá GitHub Release, server si ho
sám nainstaluje (`deploy/linux/meteo-update.sh`, časovač systemd). Postup v [deploy/linux/README.md](deploy/linux/README.md).

- Veřejný přístup jen pro čtení. API: `GET /api/forecast` (dny, hodiny, vrstvy, stav aktualizace), `GET /api/basemap`
  (reliéf + hranice), `GET /api/layers/{id}?day=yyyy-MM-dd&hour=13` (hlavička + GeoJSON; `id` např. `FlightPlan`,
  `Wind-1500`), `GET /api/point?layer=&day=&hour=&lat=&lon=` (text hodnoty pod kurzorem).
- Správa: **`/admin`** (přihlášení cookie; první spuštění založí `admin` / `pass` – změňte ho). Uživatelé (přidat,
  přejmenovat, změnit heslo, smazat), ruční aktualizace s průběhem, plán aktualizací (časy v místním čase), historie
  (začátek, trvání, výsledek, kdo spustil, běhy modelů). Hesla PBKDF2-SHA256, přihlášení max. 10 pokusů / 5 min
  z jedné adresy.
- Data serveru: vše trvalé je v jedné databázi **BTDB** (embedded key-value + ObjectDB relace, `src/Meteo.Api/Storage`):
  aktuální předpověď (řádek na hodinu, nová nahradí starou v jedné transakci), neměnná pole modelu, uživatelé,
  nastavení (plán), historie aktualizací a klíče, kterými se šifrují přihlašovací cookies. Adresář
  `Storage:DataDirectory` (výchozí `%LOCALAPPDATA%\Meteo\server\db`); `meteo.lock` brání otevření druhým procesem.
  Při prvním startu se jednorázově převezme souborová cache předpovědi a starší `admin.json`
  (`Storage:ImportLegacy`, `Storage:LegacyForecastDirectory`, `Storage:LegacyAdminFile`). Řádkové typy generuje
  `BTDB.SourceGenerator` (proto `AllowUnsafeBlocks`).
- Aktualizace: `ForecastUpdateWorker` pošle `UpdateForecastCommand` v časech plánu; zmeškaný termín (server neběžel)
  doběhne po startu, po chybě zkusí znovu za `Forecast:RetryMinutes`. `Forecast:AutoUpdate = false` (Development)
  vypne automatiku, ruční aktualizace ze správy funguje dál.
- Letiště: vrstva „Letiště (AIP)“ (přepínač v Zobrazení) – 94 letišť z AIP ČR (ŘLP ČR): index AD 1.3 z eAIP
  (`aim.rlp.cz/eaip`), polohy, výšky, dráhy a frekvence ze stránek Letecké informační příručky VFR, vojenská letiště
  z AD 2. Server je načte sám při prázdné databázi a pak každý cyklus AIRAC (28 dní), ručně ve správě; uloženo v BTDB.
  `GET /api/aerodromes` (GeoJSON, ETag). Symbol: kroužek s pruhem hlavní dráhy natočeným na skutečný kurz
  (magnetická deklinace 5,6° V), barva podle kategorie; klik otevře stránku letiště v AIP. `Aerodromes:AutoImport`.
- WPF prohlížeč a validační nástroj dál používají souborovou cache (`ForecastStore`, `%LOCALAPPDATA%\Meteo\cache`);
  obě úložiště implementují `IForecastStore` z `Meteo.Core`, Core na BTDB nezávisí.
- Průhlednost vrstvy: izoplochy se kreslí neprůhledně a reliéf se přes ně položí znovu s průhledností 1 − opacity –
  stejný výsledek jako průhlednost celé skupiny ve WPF, bez ztmavení v překryvech kumulativních polygonů.

## Použití knihovny

```csharp
using var svc = new ForecastService();          // ForecastOptions: výšky větru, denní hodiny, cache…
if (!svc.LoadCached()) await svc.UpdateAsync(progress);
var day = svc.AvailableDays[0];
VectorLayer layer = svc.GetLayer(LayerKind.Wind(1500), day, 13)!;
string geojson = ForecastService.ToGeoJson(layer);
```

## Data a zpracování

- **Den 1–2: ICON-D2** (2,2 km, do +48 h), **den 3–5: ICON-EU** (6,5 km; do +78 h po hodině, dál jen po 3 h – dny 4–5 mají termíny cca 08, 11, 14, 17 h a záření/srážky jsou průměrem 3 h). ICON-D2 nepokrývá východ mřížky
  (~18,4° v. d. a dál, tj. i část Moravy) – tyto buňky se doplňují z ICON-EU pro stejný čas.
- Vrstvy: oblačnost nízká/střední/vysoká (`clcl/clcm/clch`, plošný průměr), přeháňky (hodinová srážka `tot_prec`
  tam, kde `ww` hlásí přeháňky/bouřky; bouřky jako obrys), vítr 10 m a ve výškách 500–3000 m n. m.
  (modelové hladiny + `hhl`, pod terénem se nevykresluje).
- Pro vítr se berou modelové hladiny s rozestupem ≥ 250 m (u země hustší). Proti všem hladinám je odchylka
  RMS ≤ 1,8 km/h a stahuje se zhruba polovina dat. `ForecastOptions.MinLevelSpacing = 0` = všechny hladiny.
- Cache: `%LOCALAPPDATA%\Meteo\cache` (jen zpracovaná 5km pole, GRIB se neukládá).

## Licence dat

DWD Open Data (ICON) – uvádět zdroj „Deutscher Wetterdienst“. Copernicus GLO-90 DEM © DLR e.V. / Airbus, poskytnuto
v rámci programu Copernicus. Hranice: Natural Earth (public domain).
