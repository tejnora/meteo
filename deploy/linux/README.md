# Nasazení na Linux

Server se vydává jako **self-contained** build pro `linux-arm64` (.NET runtime je v balíku). Verze vzniká **tagem**:

```
git tag v1.2.0
git push origin v1.2.0
```

GitHub Actions (`.github/workflows/release.yml`) spustí testy, sestaví server i webového klienta a vytvoří GitHub Release
`v1.2.0` s balíkem `meteo-v1.2.0-linux-arm64.tar.gz` a kontrolním součtem. Server si každých 15 minut zkontroluje, jestli
je novější release, a když ano, sám ho nainstaluje (`meteo-update.sh`). Push bez tagu jen spustí build a testy (`ci.yml`).

## Kam se co ukládá

Všechno je pod `/opt/meteo` – stačí, aby to byl **externí disk**, na systémovém disku server nic nezapisuje
(data z DWD zpracovává v paměti, vše trvalé je v databázi BTDB):

| | | místo |
|---|---|---|
| `/opt/meteo/data/db/` | databáze: předpověď, uživatelé, plán, historie, letiště, klíče cookies – **zálohovat** | do ~1 GB (předpověď ~120 MB, BTDB uvolňuje staré verze průběžně) |
| `/opt/meteo/releases/` | poslední 3 verze serveru (self-contained) | ~360 MB |
| `/opt/meteo/tmp/` | stahování a rozbalení aktualizace | ~200 MB krátce |
| `/opt/meteo/bin/` | `meteo-update.sh` | – |

Na systémový disk jdou jen logy (journald, s vlastním limitem) a jednotky systemd v `/etc`.

Externí disk připojte přímo na `/opt/meteo`, nebo jeho adresář přes bind mount, např. v `/etc/fstab`:

```
UUID=…            /mnt/data   ext4  defaults,nofail  0 2
/mnt/data/meteo   /opt/meteo  none  bind,nofail      0 0
```

Služby mají `RequiresMountsFor=/opt/meteo`: když disk není připojený, server nenaběhne (místo aby na systémovém disku
založil prázdnou databázi).

## Jednorázová příprava serveru

Potřeba: `curl`, `jq`, `tar`, `libicu` (české formátování dat), systemd.

```
# Debian/Ubuntu
sudo apt install curl jq libicu-dev        # na novějších verzích stačí balík libicuXX

sudo useradd --system --no-create-home --shell /usr/sbin/nologin meteo
sudo mkdir -p /opt/meteo/bin /opt/meteo/data /opt/meteo/tmp /etc/meteo     # /opt/meteo = externí disk (viz výše)
sudo chown meteo:meteo /opt/meteo/data /opt/meteo/tmp
sudo cp meteo-update.sh /opt/meteo/bin/ && sudo chmod 755 /opt/meteo/bin/meteo-update.sh
sudo cp meteo.service meteo-update.service meteo-update.timer /etc/systemd/system/
sudo cp update.env.example /etc/meteo/update.env && sudo chmod 600 /etc/meteo/update.env   # token jen pro soukromé repo

sudo systemctl daemon-reload
sudo systemctl enable meteo.service
sudo /opt/meteo/bin/meteo-update.sh        # první instalace (poslední release) + start
sudo systemctl enable --now meteo-update.timer
```

Po prvním startu: přihlásit se na `/admin` (`admin` / `pass`) a **změnit heslo**. Předpověď se stáhne podle plánu,
letiště z AIP hned po startu.

## Provoz

| | |
|---|---|
| běžící verze | `readlink /opt/meteo/current`, také ve správě a dole v panelu mapy |
| ruční aktualizace | `sudo /opt/meteo/bin/meteo-update.sh` |
| návrat ke starší verzi | `sudo /opt/meteo/bin/meteo-update.sh v1.1.0` (časovač ji při další kontrole nahradí poslední verzí – na tu dobu ho zastavit: `systemctl stop meteo-update.timer`) |
| log serveru | `journalctl -u meteo -f` |
| log aktualizací | `journalctl -u meteo-update` |
| data (zálohovat) | `/opt/meteo/data/db` – předpověď, uživatelé, plán, historie, letiště, klíče cookies |

Aktualizace rozbalí verzi do `/opt/meteo/releases/<tag>`, přepne symlink `/opt/meteo/current`, restartuje službu a počká,
až server odpoví. Když neodpoví do 2 minut, vrátí předchozí verzi. Ponechávají se poslední 3 verze.

Server poslouchá jen na `127.0.0.1:5180`; ven ho vystavte přes reverzní proxy s HTTPS, např. Caddy:

```
meteo.example.cz {
    reverse_proxy 127.0.0.1:5180
}
```
