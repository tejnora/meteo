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

Nic se neinstaluje: balík obsahuje .NET runtime i knihovnu ICU (české formátování dat) a `meteo-update.sh` potřebuje
jen běžné nástroje `curl` nebo `wget`, `grep`, `awk`, `tar`, `sha256sum` a systemd nebo OpenRC. Server potřebuje
glibc 2.27 nebo novější (ne musl).

### systemd (Debian, Ubuntu, …)

```
sudo useradd --system --no-create-home --shell "$(command -v nologin || echo /bin/false)" meteo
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

### OpenRC (Gentoo, …)

OpenRC nemá časovače: kontrolu nových verzí dělá služba `meteo-update` (`meteo-update.sh --loop`, každých 15 minut).
Logy jdou do `/opt/meteo/log/` (`meteo.log`, `update.log`; nad 10 MB se přesunou do `*.log.1`).

```
sudo useradd --system --no-create-home --shell "$(command -v nologin || echo /bin/false)" meteo
sudo mkdir -p /opt/meteo/bin /opt/meteo/data /opt/meteo/tmp /opt/meteo/log /etc/meteo
sudo chown meteo:meteo /opt/meteo/data /opt/meteo/tmp /opt/meteo/log
sudo cp meteo-update.sh /opt/meteo/bin/ && sudo chmod 755 /opt/meteo/bin/meteo-update.sh
sudo cp meteo.initd /etc/init.d/meteo && sudo cp meteo-update.initd /etc/init.d/meteo-update
sudo chmod 755 /etc/init.d/meteo /etc/init.d/meteo-update

sudo rc-update add meteo default
sudo /opt/meteo/bin/meteo-update.sh        # první instalace (poslední release) + start
sudo rc-update add meteo-update default && sudo rc-service meteo-update start
```

Provoz pod OpenRC: stav `rc-service meteo status`, log `tail -f /opt/meteo/log/meteo.log` a `/opt/meteo/log/update.log`,
návrat ke starší verzi jako níže, jen se na tu dobu zastaví `rc-service meteo-update stop`.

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
