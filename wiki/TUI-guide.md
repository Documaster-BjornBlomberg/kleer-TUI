# TUI-guide (interaktivt läge)

Starta utan flaggor:

```powershell
time-reporter.exe
```

Allt fungerar med **både tangentbord och mus** (klick + skroll).

> 📷 **Skärmbilderna nedan är ASCII-illustrationer** härledda ur layoutkoden. Vill du ha
> riktiga skärmbilder: kör appen i **Windows Terminal**, ta en bild (Win+Shift+S) och lägg
> den i `wiki/images/`. Se [images/README.md](images/README.md) för vilka vyer som är bra att fånga.

---

## Huvudvyn

<!-- Byt gärna ut illustrationen mot en riktig skärmbild: ![Huvudvy](images/tui-main.png) -->

```text
┌ Arkiv ─ Rapportera ─ Kleer ─ Visa ─ Hjälp ─────────────────────────────────────────────────┐
│ Systematiq Time Reporter                                                                     │
│ [ Välj CSV... ] [ Inställningar ]   C:\...\Exempel\sample-timesheet.csv                       │
│ 4 poster · 2 dagar · 4/4 klara för Kleer · 3 med Jira-ärende                                  │
│┌ Kleer – flex & månadsmätare ───────────────────────────────────────────────────────────────┐│
││ Flex i år: +2:30   vecka: +0:45   komptid: 12:00                                             ││
││ Månad: 120:00 / 168:00 h   ▓▓▓▓▓▓▓▓▓▓▓▓▓▓░░░░░░░░░░                                           ││
│└──────────────────────────────────────────────────────────────────────────────────────────┘│
│┌ Dagar (mellanslag=markera) ─┐┌ Poster för vald dag ──────────────────────────────────────┐│
││▣ 2026-01-07 tis  2p  3.5h K:0h ││✓ DEMO-1      2h  Acme AB          Sample task – Worked… →…││
││  2026-01-08 tis  2p  3.5h K:0h ││✓ DEMO-2    1.5h  Acme AB          Bugfix – Fixed a sa… →…││
││                                ││· (rad utan tid visas med prick)                          ││
│└────────────────────────────────┘└──────────────────────────────────────────────────────────┘│
│┌ Logg / resultat ─────────────────────────────────────────────────────────────────────────┐│
││ Inläst: sample-timesheet.csv – 4 poster, 1 rader överhoppade.                              ││
││ Kleer: 0 av 2 dagar har redan inrapporterad tid.                                           ││
│└──────────────────────────────────────────────────────────────────────────────────────────┘│
│ [ Redigera rad (F2) ] [ Förhandsgranska (F5) ] [ Rapportera skarpt (F9) ]                     │
└ Ctrl+O Öppna │ F2 Redigera rad │ F5 Dry-run │ F9 Commit │ Ctrl+Q Avsluta ────────────────────┘
```

### Så tolkas listorna

**Dagar** (vänster) — en rad per datum:

```text
▣ 2026-01-07 tis  2p  3.5h  K:8h✓
│ └ datum      │   │   │     └ inrapporterat i Kleer den dagen (✓ = det finns tid, K:0h = tomt, K:? = hämtas)
▣ = markerad   │   │   └ summa timmar i CSV:n för dagen
(mellanslag)   │   └ antal poster ("p")
               └ veckodag
```

Kleer-kolumnen (`K:`) hämtas i bakgrunden vid start så att du snabbt ser **vilka dagar som
redan är rapporterade** och undviker dubbelrapportering.

**Poster för vald dag** (höger) — en rad per tidspost:

```text
✓ DEMO-1       2h  Acme AB          Sample task – Worked on…   → 34 Internal Ops / Software Eng
│ │            │   │                │                            └ Kleer-projekt / aktivitet (mappning)
│ │            │   │                └ Titel – Kommentar (från CSV-kolumnerna Titel + Coment)
│ │            │   └ Kund (Företag)
│ │            └ timmar
│ └ Jira-ärende (eller [Skapa/Sök] om inget finns)
└ status:  ✓ = klar för Kleer   ✗ = saknar mappning   · = 0 timmar
```

---

## Arbetsflöde

1. **Öppna CSV** — klicka **Välj CSV...** (eller *Arkiv ▸ Öppna CSV*, `Ctrl+O`).
   Dag-listan fylls, och Kleer-status (`K:`) hämtas i bakgrunden.
2. **Markera dagar** — **mellanslag** eller klick i Dagar-listan (flera tillåtna).
   Markerar du inget används dagen du står på.
3. **Granska** — klicka en dag för att se dess poster till höger. `✗` betyder att raden
   saknar Kleer-projekt/aktivitet.
4. **Fyll i mappning vid behov** — se nästa avsnitt.
5. **Förhandsgranska** — **F5** kör en dry-run och visar exakt vad som *skulle* rapporteras.
6. **Rapportera skarpt** — **F9**, bekräfta. Skarp körning **blockeras** om någon markerad
   rad saknar Kleer-projekt/aktivitet.

---

## Sätta Kleer-projekt & aktivitet

Alla tider måste bokföras på ett Kleer-projekt + aktivitet. Det finns två vägar:

### A) Per rad — F2 / "Redigera rad"

<!-- ![Rad-dialog](images/tui-row-dialog.png) -->

```text
┌ Rad-åtgärder ───────────────────────────────────────────────┐
│ Datum:    2026-01-08   Tid: 3h                               │
│ Text:     Internal admin                                     │
│ Kategori: globex ab|internal|administration                  │
│ Jira:     (inget)                                            │
│ Kleer:    (ingen – krävs för Kleer)                          │
│                                                              │
│ [ Skapa nytt Jira-ärende... ]                                │
│ [ Sök / koppla befintligt ärende... ]                        │
│ [ Sätt Kleer projekt + aktivitet... ]                        │
│                                              [ Stäng ]       │
└──────────────────────────────────────────────────────────────┘
```

- **Rad med Jira-ärende** → mappningen sparas per ärende (`ticketMappings`).
- **Rad utan Jira-ärende** → mappningen sparas per **kategori**
  (`Företag|Projekt|Aktivitet`) och **återanvänds automatiskt** vid framtida import.
- Du kan även skapa ett nytt Jira-ärende eller söka/koppla ett befintligt direkt härifrån.

### B) Samlat — Kleer ▸ Projektmappning

<!-- ![Projektmappning](images/tui-mapping-dialog.png) -->

```text
┌ Kleer – projektmappning ─────────────────────────────────────────────────┐
│ Markera ett Jira-ärende och välj Kleer-projekt + aktivitet via dropdown.   │
│ ┌ Jira-ärenden ───────┐ ┌ Mappning för valt ärende ──────────────────────┐│
│ │✓ DEMO-1  34 Intern…  │ │ Ärende: DEMO-1                                 ││
│ │✗ DEMO-2  (ej mappad) │ │ Projekt:   [ 34  Internal Operations      ▼ ] ││
│ │✗ DEMO-3  (ej mappad) │ │ Aktivitet: [ Software Engineering         ▼ ] ││
│ └──────────────────────┘ └────────────────────────────────────────────────┘│
│ 1/3 ärenden mappade.                                       [ Spara ][Stäng]│
└────────────────────────────────────────────────────────────────────────────┘
```

---

## Flex- & månadsmätaren

Överst visas alltid (hämtas från Kleer vid start):

- **Flex i år** och **flex denna vecka** — inrapporterat minus förväntat, bara för dagar
  som faktiskt har rapporterad tid.
- **Komptid** — Kleers löpande flexsaldo.
- **Månadsmätaren** — inrapporterat / förväntat för innevarande månad, som en progress-bar.
  Uppdateras automatiskt efter en skarp rapportering.

Öppna hela översikten via **Kleer ▸ Flex-översikt**.

---

## Teman
Byt färgtema via **Visa ▸ Tema**: **Mörk** (standard), **Ljus**, **Blå**, **Hög kontrast**,
**Matrix**. Valet sparas i `settings.json`.
