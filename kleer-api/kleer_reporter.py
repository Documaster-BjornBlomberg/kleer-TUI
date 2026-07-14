#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Kleer Time Reporter — en liten API-"översättare" mot tidsportalen på my.kleer.se.

Verktyget återskapar exakt de HTTP-anrop som webbläsaren gör när man rapporterar
tid i Kleers nya tidsportal (web2 / Remix-backenden). Det låter dig logga tid från
kommandoraden istället för att klicka i webbgränssnittet.

Bakgrund (reverse-engineerat ur HAR-loggar i ./logs-/):
  * Tidsportalen ligger på  https://my.kleer.se/web2/time-reporting/...
  * Det är en Remix-app. Data hämtas/skrivs via "loaders/actions" med query-
    parametern  ?_data=<route-id>  och svaret är JSON.
  * Att skapa en tidpost = en POST med form-urlencoded body och fältet
    intent=createEvents  till  /web2/time-reporting/day?_data=<dag-route>.
    Svar:  {"success": true}
  * Tillgängliga projekt + aktiviteter hämtas via GET på
    /web2/time-reporting/day?_data=routes/_secure  (JSON med picker-items).

Autentisering:
  Kleer loggar in med e-post/lösenord ELLER Mobilt BankID och håller sessionen i
  en cookie (JSESSIONID m.fl.). BankID går inte att automatisera, och e-post/
  lösenords-flödet är ett JSF-formulär med ViewState/nonce som är skört att
  efterlikna. Den robusta lösningen är därför: logga in i webbläsaren EN gång och
  klistra in din cookie här. Den återanvänds tills sessionen går ut (ofta
  åtskilliga timmar), då du uppdaterar den igen.

  Hämta cookien:
    1. Logga in på https://my.kleer.se i webbläsaren.
    2. Öppna DevTools (F12) ▸ fliken Network/Nätverk.
    3. Klicka runt i tidsportalen så ett anrop till my.kleer.se dyker upp.
    4. Klicka på anropet ▸ Headers ▸ Request Headers ▸ kopiera HELA värdet
       efter "cookie:".  (Alternativt: Application ▸ Cookies ▸ my.kleer.se.)
    5. Spara den:  python kleer_reporter.py set-cookie   (klistra in, Enter)
       eller lägg den i filen  kleer-cookie.txt  bredvid skriptet,
       eller sätt miljövariabeln  KLEER_COOKIE.

Säkerhet: precis som syster-verktyget för Jira kör detta i DRY-RUN som standard.
Inget skrivs till Kleer förrän du anger --commit.
"""

from __future__ import annotations

import argparse
import datetime as dt
import json
import os
import sys
from pathlib import Path
from urllib.parse import urlencode

try:
    import requests
except ImportError:
    sys.stderr.write(
        "Saknar beroendet 'requests'. Installera med:\n"
        "    python -m pip install requests\n"
    )
    sys.exit(2)

# --------------------------------------------------------------------------- #
# Konstanter — exakt återgivna ur HAR-loggarna i ./logs-/raport-rid/          #
# --------------------------------------------------------------------------- #

BASE_URL = "https://my.kleer.se"

# Remix "route id":n, redan URL-kodade precis som webbläsaren skickar dem.
#   day:    routes/_secure._app+/time-reporting+/day.($year).($month).($day)
#   secure: routes/_secure   (innehåller projekt-/aktivitets-listorna)
DAY_DATA_ENC = (
    "routes%2F_secure._app%2B%2Ftime-reporting%2B%2Fday."
    "%28%24year%29.%28%24month%29.%28%24day%29"
)
SECURE_DATA_ENC = "routes%2F_secure"

URL_DAY_ACTION = f"{BASE_URL}/web2/time-reporting/day?_data={DAY_DATA_ENC}"
URL_SECURE_LOADER = f"{BASE_URL}/web2/time-reporting/day?_data={SECURE_DATA_ENC}"
URL_DAY_LOADER = f"{BASE_URL}/web2/time-reporting/day?_data={DAY_DATA_ENC}"
# Den nya tidsportalen (web2) har en EGEN inloggning – ett vanligt Remix-formulär
# (POST email/password/redirectTo, inget CSRF-token, ingen ViewState).
URL_LOGIN = f"{BASE_URL}/web2/login"

USER_AGENT = (
    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
    "(KHTML, like Gecko) Chrome/149.0.0.0 Safari/537.36"
)

SCRIPT_DIR = Path(__file__).resolve().parent
SETTINGS_PATH = SCRIPT_DIR / "kleer-settings.json"
COOKIE_FILE = SCRIPT_DIR / "kleer-cookie.txt"
CREDENTIALS_FILE = SCRIPT_DIR / "kleer-credentials.json"
LOG_DIR = SCRIPT_DIR / "logg"
RECEIPT_DIR = SCRIPT_DIR / "raport"

DEFAULT_SETTINGS = {
    "baseUrl": BASE_URL,
    # Platshållare för standardprojekt/-aktivitet. Kör `projects --activities` för att hitta
    # dina riktiga id:n och sätt dem i kleer-settings.json (som är gitignore:ad).
    "defaultProject": {
        "id": 0,
        "name": "",
        "number": "",
        "clientName": "",
    },
    "defaultActivity": {
        "id": "",
        "name": "",
        "billable": True,
    },
    "cookieFile": "kleer-cookie.txt",
    "credentialsFile": "kleer-credentials.json",
}


# --------------------------------------------------------------------------- #
# Hjälpare                                                                     #
# --------------------------------------------------------------------------- #

def eprint(*args, **kwargs):
    print(*args, file=sys.stderr, **kwargs)


def load_settings() -> dict:
    if SETTINGS_PATH.exists():
        try:
            data = json.loads(SETTINGS_PATH.read_text(encoding="utf-8"))
        except json.JSONDecodeError as e:
            eprint(f"VARNING: kunde inte läsa {SETTINGS_PATH.name}: {e}. Använder standard.")
            return dict(DEFAULT_SETTINGS)
        # Fyll i ev. saknade nycklar
        merged = dict(DEFAULT_SETTINGS)
        merged.update(data)
        return merged
    # Skapa standardfil vid första körning
    SETTINGS_PATH.write_text(
        json.dumps(DEFAULT_SETTINGS, indent=2, ensure_ascii=False), encoding="utf-8"
    )
    print(f"Skapade standardinställningar: {SETTINGS_PATH.name}")
    return dict(DEFAULT_SETTINGS)


def resolve_cookie(cli_cookie: str | None, settings: dict) -> str | None:
    """Cookie-läsordning: --cookie  >  $KLEER_COOKIE  >  kleer-cookie.txt."""
    if cli_cookie:
        return cli_cookie.strip()
    env = os.environ.get("KLEER_COOKIE")
    if env:
        return env.strip()
    cookie_path = SCRIPT_DIR / settings.get("cookieFile", "kleer-cookie.txt")
    if cookie_path.exists():
        txt = cookie_path.read_text(encoding="utf-8").strip()
        if txt:
            return txt
    return None


def make_session(cookie: str) -> requests.Session:
    s = requests.Session()
    s.headers.update(
        {
            "User-Agent": USER_AGENT,
            "Accept": "*/*",
            "Accept-Language": "sv-SE,sv;q=0.9,en;q=0.8",
            "Cookie": cookie,
        }
    )
    return s


def parse_remix_json(text: str) -> dict:
    """
    Remix-loaders kan svara med JSON följt av extra "deferred"-rader
    (t.ex.  data:{...}). Vi tar bara det första JSON-objektet.
    """
    obj, _ = json.JSONDecoder().raw_decode(text.lstrip())
    return obj


def auth_problem(resp: requests.Response) -> str | None:
    """
    Returnerar ett felmeddelande om svaret betyder "ej inloggad", annars None.

    Kleers Remix-backend svarar inte med en vanlig 302 utan med
    HTTP 204 + headern  x-remix-redirect: /web2/login  när sessionen saknas/utgått.
    """
    redirect = resp.headers.get("x-remix-redirect")
    if redirect:
        return (f"Kleer omdirigerar till {redirect} (status {resp.status_code}) "
                "— sessionen gäller inte för web2-tidsportalen.")
    if resp.status_code in (301, 302, 303, 307, 308):
        loc = resp.headers.get("location", "?")
        return f"Omdirigering till {loc} (status {resp.status_code}) — ej inloggad."
    ctype = resp.headers.get("content-type", "")
    if "application/json" in ctype:
        return None
    body = resp.text.lstrip()
    if body.startswith("{") or body.startswith("["):
        return None
    return f"Fick inget JSON-svar (status {resp.status_code}) — troligen utgången cookie."


class AuthError(Exception):
    """Kastas när vi varken har giltig cookie eller kan logga in."""


def read_credentials(args, settings, quiet: bool = False) -> dict | None:
    """
    E-post/lösenord-läsordning:  --email/--password  >  miljövariabler  >
    kleer-credentials.json.  Returnerar None om inget komplett par hittas.
    """
    email = getattr(args, "email", None) or os.environ.get("KLEER_EMAIL")
    password = getattr(args, "password", None) or os.environ.get("KLEER_PASSWORD")
    if email and password:
        return {"email": email, "password": password, "redirectTo": "/web2/dashboard"}
    path = SCRIPT_DIR / settings.get("credentialsFile", "kleer-credentials.json")
    if path.exists():
        try:
            data = json.loads(path.read_text(encoding="utf-8"))
        except json.JSONDecodeError as e:
            if not quiet:
                eprint(f"Kunde inte läsa {path.name}: {e}")
            return None
        if data.get("email") and data.get("password"):
            return {
                "email": data["email"],
                "password": data["password"],
                "redirectTo": data.get("redirectTo") or "/web2/dashboard",
            }
        if not quiet:
            eprint(f"{path.name} saknar 'email' och/eller 'password'.")
    return None


def cookies_to_header(session: requests.Session) -> str:
    """
    Serialiserar Kleer-cookies ur en session till en 'namn=värde; ...'-sträng.
    web2 och web kan båda heta JSESSIONID (olika path) – vi behåller den som
    gäller för /web2 så att den sparade cookien fungerar mot tidsportalen.
    """
    def prio(c) -> int:
        p = c.path or "/"
        if p.startswith("/web2"):
            return 3
        if p == "/":
            return 2
        if p.startswith("/web"):
            return 1
        return 0

    best: dict[str, object] = {}
    for c in session.cookies:
        if "kleer.se" not in (c.domain or ""):
            continue
        if c.name not in best or prio(c) > prio(best[c.name]):
            best[c.name] = c
    return "; ".join(f"{c.name}={c.value}" for c in best.values())


def do_login(creds: dict) -> requests.Session:
    """
    Loggar in mot /web2/login med e-post/lösenord och returnerar en session vars
    cookie-jar håller den giltiga web2-sessionen. Kastar AuthError vid misslyckande.
    """
    s = requests.Session()
    s.headers.update({"User-Agent": USER_AGENT, "Accept-Language": "sv-SE,sv;q=0.9,en;q=0.8"})
    # Hämta login-sidan först (etablerar ev. cookies som servern förväntar sig)
    try:
        s.get(URL_LOGIN, timeout=30)
    except requests.RequestException as e:
        raise AuthError(f"Kunde inte nå login-sidan: {e}")

    form = {
        "email": creds["email"],
        "password": creds["password"],
        "redirectTo": creds.get("redirectTo", "/web2/dashboard"),
    }
    try:
        s.post(
            URL_LOGIN,
            data=form,
            allow_redirects=False,
            timeout=30,
            headers={
                "Content-Type": "application/x-www-form-urlencoded",
                "Origin": BASE_URL,
                "Referer": URL_LOGIN,
                "Accept": "text/html,application/xhtml+xml",
            },
        )
    except requests.RequestException as e:
        raise AuthError(f"Nätverksfel vid inloggning: {e}")

    # Verifiera genom att hämta projekt-loadern i samma session (path-medveten jar)
    v = s.get(URL_SECURE_LOADER, allow_redirects=False, timeout=30)
    if auth_problem(v) is None:
        return s
    raise AuthError(
        "Inloggningen avvisades — kontrollera e-post/lösenord i kleer-credentials.json. "
        "(Använder kontot Mobilt BankID istället för lösenord fungerar inte här.)"
    )


def get_authed_session(args, settings) -> tuple[requests.Session, str, dict]:
    """
    Returnerar (session, cookie_header, picker) som är autentiserad mot web2.
    `picker` är _secure-loaderns JSON (projekt-/aktivitetslistor).
    Strategi:
      1. Finns en sparad/angiven cookie och den är giltig → använd den.
      2. Annars, finns credentials → logga in, spara färsk cookie, använd den.
      3. Annars → AuthError med vägledning.
    """
    cookie = resolve_cookie(getattr(args, "cookie", None), settings)
    if cookie:
        s = make_session(cookie)
        r = s.get(URL_SECURE_LOADER, allow_redirects=False, timeout=30)
        if auth_problem(r) is None:
            return s, cookie, parse_remix_json(r.text)
        # cookie utgången – faller igenom till login om möjligt

    creds = read_credentials(args, settings, quiet=True)
    if creds:
        s = do_login(creds)
        header = cookies_to_header(s)
        if header:
            COOKIE_FILE.write_text(header, encoding="utf-8")
        r = s.get(URL_SECURE_LOADER, allow_redirects=False, timeout=30)
        picker = parse_remix_json(r.text) if auth_problem(r) is None else {}
        return s, header, picker

    raise AuthError(
        "Ingen giltig session. Gör något av:\n"
        "  * Skapa kleer-credentials.json (email + password) och kör igen, eller\n"
        "  * spara en färsk cookie från ett /web2-anrop med  set-cookie."
    )


def try_picker_no_login(args, settings) -> dict | None:
    """
    Hämtar picker-datan med en BEFINTLIG cookie utan att logga in (för dry-run).
    Returnerar None om ingen giltig cookie finns – då sker uppslag offline/ej alls.
    """
    cookie = resolve_cookie(getattr(args, "cookie", None), settings)
    if not cookie:
        return None
    try:
        r = make_session(cookie).get(URL_SECURE_LOADER, allow_redirects=False, timeout=30)
    except requests.RequestException:
        return None
    if auth_problem(r):
        return None
    return parse_remix_json(r.text)


def parse_hours(value: str) -> tuple[int, str, str, str]:
    """
    Tolkar timangivelse och returnerar (minuter, HH:MM, decimal, input)
    i exakt det format Kleer förväntar sig.

    Accepterar:  '2:30'  '2.5'  '2,5'  '0:45'  '8'
    Exempel:
        '2:30' -> (150, '2:30', '2.5',  '2:30')
        '1.25' -> (75,  '1:15', '1.25', '1:15')
    """
    raw = value.strip().replace(",", ".")
    if ":" in raw:
        h_str, m_str = raw.split(":", 1)
        h = int(h_str) if h_str else 0
        m = int(m_str) if m_str else 0
        if m >= 60:
            raise ValueError(f"Ogiltiga minuter i '{value}' (>= 60).")
        minutes = h * 60 + m
    else:
        dec = float(raw)
        minutes = int(round(dec * 60))
    if minutes <= 0:
        raise ValueError(f"Timmar måste vara > 0 (fick '{value}').")
    hhmm = f"{minutes // 60}:{minutes % 60:02d}"
    # Kleer skickar decimalen punkt-separerad och utan onödiga nollor (t.ex. 2.5, 1.25)
    decimal = ("%g" % (minutes / 60.0))
    return minutes, hhmm, decimal, hhmm


def resolve_date(spec: str | None) -> dt.date:
    if not spec or spec.lower() in ("today", "idag"):
        return dt.date.today()
    if spec.lower() in ("yesterday", "igår", "igar"):
        return dt.date.today() - dt.timedelta(days=1)
    return dt.date.fromisoformat(spec)  # YYYY-MM-DD


def build_report_body(
    project: dict, activity: dict, comment: str, date: dt.date,
    hhmm: str, decimal: str, internal_comment: str | None,
) -> list[tuple[str, str]]:
    """Bygger form-fälten i samma ordning som webbläsaren skickade dem."""
    fields: list[tuple[str, str]] = [
        ("intent", "createEvents"),
        ("pickerIsValid", "true"),
        ("project.id", str(project["id"])),
        ("project.name", project["name"]),
        ("project.number", str(project.get("number", ""))),
        ("project.clientName", project.get("clientName", "")),
        ("activityId", activity["id"]),
        ("activity.name", activity["name"]),
        ("activity.billable", "true" if activity.get("billable", True) else "false"),
        ("externalComment", comment),
    ]
    if internal_comment:
        fields.append(("internalComment", internal_comment))
    fields += [
        ("days[0].date", date.isoformat()),
        ("days[0].hours.HH:MM", hhmm),
        ("days[0].hours.decimal", decimal),
        ("days[0].hours.input", hhmm),
    ]
    return fields


# --------------------------------------------------------------------------- #
# Uppslag av projekt & aktivitet ur picker-datan (_secure-loadern)            #
# --------------------------------------------------------------------------- #

def list_projects(picker: dict) -> list[dict]:
    return [p for p in picker.get("projectAbsencePickerItems", []) if p.get("type") == "project"]


def resolve_project(picker: dict, spec) -> dict:
    """
    Hittar ett projekt utifrån id, projektnummer eller (del av) namn.
    Returnerar dict med id/name/number/clientName/activities. Kastar ValueError
    om inget – eller flera tvetydiga – matchar.
    """
    items = list_projects(picker)
    s = str(spec).strip()
    sl = s.lower()
    for p in items:                                   # exakt id
        if str(p["id"]) == s:
            return _project_dict(p)
    for p in items:                                   # exakt projektnummer
        if str(p.get("projectNumber", "")) == s:
            return _project_dict(p)
    matches = [p for p in items                        # namn innehåller
               if sl in (p.get("projectName") or p.get("name", "")).lower()]
    if len(matches) == 1:
        return _project_dict(matches[0])
    if len(matches) > 1:
        namn = ", ".join(f"{p.get('projectNumber')}-{p.get('projectName')}" for p in matches)
        raise ValueError(f"Flera projekt matchar '{spec}': {namn}. Var mer specifik (ange id/nummer).")
    raise ValueError(f"Hittade inget projekt som matchar '{spec}'. Kör 'projects' för listan.")


def resolve_activity(picker: dict, spec) -> dict:
    """Hittar en aktivitet utifrån id eller (del av) namn."""
    acts = picker.get("activityPickerItems", [])
    s = str(spec).strip()
    sl = s.lower()
    for a in acts:                                    # exakt id
        if str(a["id"]) == s:
            return _activity_dict(a)
    exact = [a for a in acts if a.get("name", "").strip().lower() == sl]
    if len(exact) == 1:
        return _activity_dict(exact[0])
    matches = [a for a in acts if sl in a.get("name", "").strip().lower()]
    if len(matches) == 1:
        return _activity_dict(matches[0])
    if len(matches) > 1:
        namn = ", ".join(a.get("name", "").strip() for a in matches[:8])
        raise ValueError(f"Flera aktiviteter matchar '{spec}': {namn}. Var mer specifik (ange id).")
    raise ValueError(f"Hittade ingen aktivitet som matchar '{spec}'. Kör 'projects --activities'.")


def _project_dict(p: dict) -> dict:
    return {
        "id": p["id"],
        "name": p.get("projectName") or p.get("name", ""),
        "number": p.get("projectNumber", ""),
        "clientName": p.get("clientName", ""),
        "activities": p.get("activities", []),
        "allActivities": p.get("allActivities", False),
    }


def _activity_dict(a: dict) -> dict:
    return {
        "id": a["id"],
        "name": a.get("name", "").strip(),
        "billable": a.get("billable", True),
        "requiredFields": a.get("requiredFields", []),
    }


# --------------------------------------------------------------------------- #
# Loggning & kvitto                                                           #
# --------------------------------------------------------------------------- #

def log_line(msg: str):
    LOG_DIR.mkdir(parents=True, exist_ok=True)
    today = dt.date.today().isoformat()
    stamp = dt.datetime.now().strftime("%H:%M:%S")
    with (LOG_DIR / f"log-{today}.txt").open("a", encoding="utf-8") as f:
        f.write(f"[{stamp}] {msg}\n")


def write_receipt(date: dt.date, body: list[tuple[str, str]], result: str, committed: bool):
    folder = RECEIPT_DIR / f"{date.year:04d}" / f"{date.month:02d}" / f"{date.day:02d}"
    folder.mkdir(parents=True, exist_ok=True)
    stamp = dt.datetime.now().strftime("%H-%M-%S")
    mode = "commit" if committed else "dryrun"
    path = folder / f"report-{stamp}-{mode}.json"
    receipt = {
        "timestamp": dt.datetime.now().isoformat(timespec="seconds"),
        "committed": committed,
        "result": result,
        "request": {"url": URL_DAY_ACTION, "fields": dict(body)},
    }
    path.write_text(json.dumps(receipt, indent=2, ensure_ascii=False), encoding="utf-8")
    return path


# --------------------------------------------------------------------------- #
# Kommandon                                                                    #
# --------------------------------------------------------------------------- #

def cmd_set_cookie(args, settings):
    if args.from_file:
        value = Path(args.from_file).read_text(encoding="utf-8").strip()
    elif args.value:
        value = args.value.strip()
    else:
        eprint("Klistra in hela cookie-strängen (raden som följer efter 'cookie:' "
               "i DevTools), tryck sedan Enter:")
        value = sys.stdin.readline().strip()
    if not value:
        eprint("Ingen cookie angavs — avbryter.")
        return 1
    COOKIE_FILE.write_text(value, encoding="utf-8")
    print(f"Sparade cookie ({len(value)} tecken) till {COOKIE_FILE.name}.")
    print("Tips: kör  python kleer_reporter.py whoami  för att verifiera sessionen.")
    return 0


def cmd_login(args, settings):
    creds = read_credentials(args, settings)
    if not creds:
        eprint("Hittade inga uppgifter. Skapa kleer-credentials.json (email + password), "
               "använd --email/--password, eller sätt KLEER_EMAIL/KLEER_PASSWORD.")
        return 1
    try:
        s = do_login(creds)
    except AuthError as e:
        eprint(str(e))
        log_line(f"LOGIN FAIL {creds['email']}")
        return 1
    header = cookies_to_header(s)
    if header:
        COOKIE_FILE.write_text(header, encoding="utf-8")
    print(f"Inloggad som {creds['email']}. Sparade session-cookie till {COOKIE_FILE.name}.")
    log_line(f"LOGIN OK {creds['email']}")
    return 0


def cmd_whoami(args, settings):
    try:
        s, _, data = get_authed_session(args, settings)
    except AuthError as e:
        eprint(str(e))
        return 1
    if not data:
        eprint("Sessionen blev ogiltig direkt efter autentisering — försök igen.")
        return 1
    projects = list_projects(data)
    activities = data.get("activityPickerItems", [])
    print("Inloggad mot Kleer. Sessionen är giltig.")
    print(f"  Tillgängliga projekt:   {len(projects)}")
    print(f"  Tillgängliga aktiviteter: {len(activities)}")
    dp = settings.get("defaultProject", {})
    da = settings.get("defaultActivity", {})
    print(f"  Standardprojekt:   {dp.get('number')} - {dp.get('name')} (id {dp.get('id')})")
    print(f"  Standardaktivitet: {da.get('name')} (id {da.get('id')})")
    return 0


def _format_activity_line(a: dict) -> str:
    flag = "fakturerbar" if a.get("billable") else "ej fakt."
    req = (" krav:" + ",".join(a["requiredFields"])) if a.get("requiredFields") else ""
    return f"  {a['id']}  {a.get('name','').strip():<45} [{flag}]{req}"


def cmd_projects(args, settings):
    try:
        _, _, data = get_authed_session(args, settings)
    except AuthError as e:
        eprint(str(e))
        return 1
    if not data:
        eprint("Sessionen blev ogiltig direkt efter autentisering — försök igen.")
        return 1

    activities = data.get("activityPickerItems", [])
    by_id = {a["id"]: a for a in activities}

    # Filtrera på ett specifikt projekt → visa dess TILLÅTNA aktiviteter
    if getattr(args, "project", None):
        try:
            proj = resolve_project(data, args.project)
        except ValueError as e:
            eprint(str(e))
            return 1
        print(f"Projekt {proj['number']} - {proj['name']}  (id {proj['id']}, "
              f"kund {proj['clientName'] or '(internt)'})")
        print("Tillåtna aktiviteter:")
        if proj["allActivities"] or not proj["activities"]:
            print("  (alla aktiviteter tillåtna)" if proj["allActivities"]
                  else "  (inga aktiviteter kopplade till projektet)")
        for aid in proj["activities"]:
            a = by_id.get(aid)
            print(_format_activity_line(a) if a else f"  {aid}  (okänd aktivitet)")
        return 0

    print("=== PROJEKT (project.id  nr  namn  —  kund) ===")
    for p in list_projects(data):
        print(f"  {p['id']:>8}  {p.get('projectNumber',''):>3}  "
              f"{p.get('projectName', p.get('name','')):<28}  — {p.get('clientName','') or '(internt)'}")
    if args.activities:
        print("\n=== AKTIVITETER (activityId  —  namn  [billable]) ===")
        for a in activities:
            print(_format_activity_line(a))
    else:
        print("\n(lägg till --activities för alla aktiviteter, eller "
              "--project <id/nr/namn> för ett projekts tillåtna aktiviteter)")
    return 0


def cmd_report(args, settings):
    # --- Lös ut värden ---
    try:
        minutes, hhmm, decimal, _ = parse_hours(args.hours)
    except ValueError as e:
        eprint(f"Fel i --hours: {e}")
        return 2
    try:
        date = resolve_date(args.date)
    except ValueError as e:
        eprint(f"Fel i --date: {e}")
        return 2

    # Vad ska rapporteras på? (id, projektnummer eller namn – slås upp mot Kleer)
    project_spec = args.project or (settings.get("defaultProject") or {}).get("id")
    activity_spec = args.activity or (settings.get("defaultActivity") or {}).get("id")
    if not project_spec or not activity_spec:
        eprint("Saknar projekt eller aktivitet. Ange --project/--activity eller sätt "
               "defaultProject/defaultActivity i kleer-settings.json.")
        return 2

    # Hämta picker-datan: skarp körning loggar in vid behov, dry-run använder
    # bara en befintlig cookie (kontaktar inte Kleer om ingen finns).
    session = None
    if args.commit:
        try:
            session, _, picker = get_authed_session(args, settings)
        except AuthError as e:
            eprint(str(e))
            return 1
        if not picker:
            eprint("Kunde inte hämta projekt-/aktivitetslistan trots inloggning.")
            return 1
    else:
        picker = try_picker_no_login(args, settings)

    warnings: list[str] = []
    verified = bool(picker)
    if verified:
        try:
            project = resolve_project(picker, project_spec)
            activity = resolve_activity(picker, activity_spec)
        except ValueError as e:
            eprint(str(e))
            return 1
        if args.project_name: project["name"] = args.project_name
        if args.project_number: project["number"] = args.project_number
        if args.client_name: project["clientName"] = args.client_name
        if args.activity_name: activity["name"] = args.activity_name
        if (not project["allActivities"] and project["activities"]
                and activity["id"] not in project["activities"]):
            warnings.append(f"Aktiviteten '{activity['name']}' är inte i projektets tillåtna "
                            f"lista – Kleer kan avvisa den (se: projects --project {project['id']}).")
        if "InternalComment" in activity.get("requiredFields", []) and not args.internal_comment:
            warnings.append("Aktiviteten kräver internkommentar – lägg till --internal-comment \"...\".")
    else:
        # Offline dry-run: använd settings-default + ev. CLI-överstyrning (kräver projekt-id)
        if args.project and not str(args.project).isdigit():
            eprint("Kan inte slå upp projekt på namn utan session. Kör 'login' först "
                   "(eller spara en cookie), eller ange projekt-id.")
            return 2
        project = dict(settings.get("defaultProject", {}))
        activity = dict(settings.get("defaultActivity", {}))
        if args.project: project["id"] = int(args.project)
        if args.project_name: project["name"] = args.project_name
        if args.project_number: project["number"] = args.project_number
        if args.client_name: project["clientName"] = args.client_name
        if args.activity: activity["id"] = args.activity
        if args.activity_name: activity["name"] = args.activity_name

    body = build_report_body(
        project, activity, args.comment, date, hhmm, decimal, args.internal_comment
    )
    encoded = urlencode(body)

    # --- Visa vad som kommer skickas ---
    bill = "fakturerbar" if activity.get("billable", True) else "ej fakturerbar"
    print("-" * 62)
    print(f"  Datum:       {date.isoformat()}")
    print(f"  Tid:         {hhmm}  ({decimal} h, {minutes} min)")
    print(f"  Projekt:     {project.get('number')} - {project.get('name')}  "
          f"(id {project.get('id')}, kund {project.get('clientName') or '(internt)'})")
    print(f"  Aktivitet:   {activity.get('name')}  (id {activity.get('id')}) [{bill}]")
    print(f"  Kommentar:   {args.comment!r}")
    if args.internal_comment:
        print(f"  Internkommentar: {args.internal_comment!r}")
    print(f"  Uppslag:     {'verifierat mot Kleer' if verified else 'EJ verifierat (ingen session)'}")
    print(f"  Endpoint:    POST {URL_DAY_ACTION}")
    print("-" * 62)
    for w in warnings:
        print(f"  VARNING: {w}")

    if not args.commit:
        print("\nDRY-RUN — inget skrevs. Lägg till --commit för att rapportera skarpt.")
        print("\nForm-body som skulle skickas:")
        print("  " + encoded)
        receipt = write_receipt(date, body, "dry-run (ej skickat)", committed=False)
        print(f"\nKvitto: {receipt}")
        log_line(f"DRY-RUN {date} {hhmm} '{args.comment}' projekt={project.get('id')} aktivitet={activity.get('id')}")
        return 0

    # --- Skarp körning (session redan autentiserad och picker hämtad ovan) ---
    session.headers.update(
        {
            "Content-Type": "application/x-www-form-urlencoded;charset=UTF-8",
            "Origin": BASE_URL,
            "Referer": f"{BASE_URL}/web2/time-reporting/day",
        }
    )
    try:
        r = session.post(URL_DAY_ACTION, data=encoded, timeout=30, allow_redirects=False)
    except requests.RequestException as e:
        eprint(f"Nätverksfel: {e}")
        log_line(f"FEL nätverk: {e}")
        return 1

    problem = auth_problem(r)
    if problem:
        eprint(f"Ej inloggad: {problem}\nUppdatera cookien med  set-cookie  och försök igen.")
        log_line(f"FEL auth status={r.status_code} {problem}")
        return 1

    ok = False
    try:
        payload = r.json()
        ok = bool(payload.get("success"))
        result_text = json.dumps(payload, ensure_ascii=False)
    except ValueError:
        result_text = r.text[:500]

    receipt = write_receipt(date, body, result_text, committed=True)
    if ok:
        print(f"\n[OK] KLART - Kleer svarade: {result_text}")
        print(f"Kvitto: {receipt}")
        log_line(f"COMMIT OK {date} {hhmm} '{args.comment}' -> {result_text}")
        return 0
    else:
        eprint(f"\n[FEL] Nagot gick fel (HTTP {r.status_code}): {result_text}")
        print(f"Kvitto: {receipt}")
        log_line(f"COMMIT FAIL {date} status={r.status_code} -> {result_text}")
        return 1


# --------------------------------------------------------------------------- #
# CLI                                                                          #
# --------------------------------------------------------------------------- #

def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(
        prog="kleer_reporter.py",
        description="Rapportera tid till Kleer (my.kleer.se) från kommandoraden.",
        formatter_class=argparse.RawDescriptionHelpFormatter,
        epilog=(
            "Exempel:\n"
            "  python kleer_reporter.py login            (läser kleer-credentials.json)\n"
            "  python kleer_reporter.py whoami\n"
            "  python kleer_reporter.py projects --activities\n"
            "  python kleer_reporter.py report --hours 2:30 --comment \"gg-test\"\n"
            "  python kleer_reporter.py report --hours 2:30 --comment \"gg-test\" --commit\n"
        ),
    )
    sub = p.add_subparsers(dest="command", required=True)

    lp = sub.add_parser("login", help="Logga in med e-post/lösenord och spara sessionen")
    lp.add_argument("--email", help="E-post (annars kleer-credentials.json / KLEER_EMAIL)")
    lp.add_argument("--password", help="Lösenord (undvik i skal-historik; använd hellre filen)")
    lp.set_defaults(func=cmd_login)

    sp = sub.add_parser("set-cookie", help="Spara session-cookie från webbläsaren")
    sp.add_argument("--from-file", help="Läs cookie ur fil istället för att klistra in")
    sp.add_argument("--value", help="Ange cookie direkt (undvik i delat skal-historik)")
    sp.set_defaults(func=cmd_set_cookie)

    wp = sub.add_parser("whoami", help="Verifiera att sessionen/cookien är giltig")
    wp.add_argument("--cookie", help="Cookie-sträng (annars fil/miljövariabel)")
    wp.set_defaults(func=cmd_whoami)

    pp = sub.add_parser("projects", help="Lista tillgängliga projekt (och aktiviteter)")
    pp.add_argument("--activities", action="store_true", help="Lista även alla aktiviteter")
    pp.add_argument("--project", help="Visa ett projekts tillåtna aktiviteter (id/nr/namn)")
    pp.add_argument("--cookie", help="Cookie-sträng (annars fil/miljövariabel)")
    pp.set_defaults(func=cmd_projects)

    rp = sub.add_parser("report", help="Rapportera tid (dry-run om inte --commit)")
    rp.add_argument("--hours", required=True, help="Tid, t.ex. 2:30 eller 2.5")
    rp.add_argument("--comment", required=True, help="Extern kommentar (syns på posten)")
    rp.add_argument("--date", help="today | yesterday | YYYY-MM-DD (default: idag)")
    rp.add_argument("--internal-comment", help="Internkommentar (krävs av vissa aktiviteter)")
    rp.add_argument("--project", help="Projekt: id, nummer eller namn (slås upp; annars default)")
    rp.add_argument("--project-name", help="Skriv över projektnamn (sällan nödvändigt)")
    rp.add_argument("--project-number", help="Skriv över projektnummer (sällan nödvändigt)")
    rp.add_argument("--client-name", help="Skriv över kundnamn (sällan nödvändigt)")
    rp.add_argument("--activity", help="Aktivitet: id eller namn (slås upp; annars default)")
    rp.add_argument("--activity-name", help="Skriv över aktivitetsnamn (sällan nödvändigt)")
    rp.add_argument("--commit", action="store_true", help="Skriv skarpt till Kleer")
    rp.add_argument("--cookie", help="Cookie-sträng (annars fil/miljövariabel)")
    rp.set_defaults(func=cmd_report)

    return p


def main(argv=None) -> int:
    # Windows-konsolen är ofta cp1252; tvinga UTF-8 så svenska tecken funkar.
    for stream in (sys.stdout, sys.stderr):
        try:
            stream.reconfigure(encoding="utf-8")
        except (AttributeError, ValueError):
            pass
    args = build_parser().parse_args(argv)
    settings = load_settings()
    return args.func(args, settings)


if __name__ == "__main__":
    raise SystemExit(main())
