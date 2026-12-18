# 17. Import, export și GIS

> [← Înapoi la pagina principală a Ghidului utilizatorului](README.md)

ThIDE face legătura între Therion și celelalte formate din trusa unui speolog — alte programe de
topografie, GIS, GPS și date de relief. Majoritatea se află în meniul **Unelte**.

## Import în Therion

Cele trei comenzi de **import** din meniul **Unelte** convertesc date externe în construcții Therion
pe care le puteți apoi integra în proiect:

| Import | Format sursă | Devine |
|---|---|---|
| **Unelte → Importă topografie (Survex / Compass)…** | `.svx` (Survex), `.dat` (Compass), `.csv`/`.tsv` (un tabel de vize) | O topografie Therion `.th` |
| **Unelte → Importă DEM ca suprafață (.asc)…** | Grilă ESRI ASCII | Un bloc Therion `surface` |
| **Unelte → Importă puncte GPX (→ fix)…** | `.gpx` | Linii `fix` (stații georeferențiate) |

După import, adăugați fișierul nou în thconfig (`input`/`source`) și compilați. Dacă un import
eșuează, o notificare vă spune de ce.

### Tabele de vize (foi de calcul, CSV, PocketTopo, DistoX)

**Editare → Lipește ca date de vize…** (disponibilă și în meniul contextual al editorului, la clic
dreapta) transformă un tabel de vize într-un bloc Therion `data`: selecția, dacă există una, altfel
conținutul clipboardului. Dialogul arată tabelul și blocul unul lângă altul; modificați setările
oricărei părți, iar blocul se actualizează.

- **Coloanele** se iau dintr-un rând de antet (`From`, `To`, `Length (m)`, `Azimuth`, `Inclination`,
  `Left`… și sinonimele obișnuite) sau, în lipsa lui, din numărul de coloane: 3 = length compass
  clino, 5 = from to length compass clino, 9 = la fel, plus left right up down. Scrieți propria listă
  (`to from tape bearing gradient -`, unde `-` omite o coloană) când deducția automată este greșită.
- **Separatori** — tabulatoare, punct și virgulă, virgule (sunt permise celule între ghilimele) sau
  spații; virgula zecimală (`3,25`) este recunoscută.
- **Unități** — `ft` / `feet` în antetul coloanei de lungime produce `units length feet`; dacă există
  valori de azimut peste 360, dar niciuna peste 400, ele sunt citite ca grade centesimale. Puteți schimba
  oricare dintre ele în dialog.
- **Un tabel fără stații** (date descărcate direct din instrument) primește stații numerotate
  crescător începând cu *Prima stație*, pentru care se sugerează ultima stație dinaintea cursorului.
  Trei măsurători aproape identice la rând (obiceiul DistoX) devin o singură viză, cu valorile mediate, iar
  măsurătorile singure devin radieri din stația curentă; setați *Măsurători pe viză* la 0 pentru ca fiecare măsurătoare să devină viză.
- **Verificări** — lungimi negative sau foarte mari, azimut sau înclinare în afara domeniului, un
  viză de la o stație la ea însăși, celule care nu sunt numere: fiecare problemă este listată cu linia ei.
  Un rând căruia îi lipsește o valoare este citit ca radiere doar într-un tabel în care niciun rând nu
  are lungimea completă (PocketTopo); în orice alt tabel este raportat ca viză cu o valoare lipsă
  și este omis. Marcați radierile cu `-` în coloana *to*.
- **Unde ajunge** — dialogul afișează, deasupra blocului, locul inserării (*Se inserează în: fișier,
  centreline de la linia N*). Cu cursorul (sau selecția) într-un `centreline`, blocul merge acolo; în altă parte
  dintr-o topografie, merge în ultimul `centreline` al topografiei respective, înainte de
  `endcentreline`, sau într-unul nou la sfârșitul topografiei. În afara oricărei topografii, dialogul
  refuză și spune acest lucru, în loc să scrie blocul deasupra liniei `encoding`.

Același mecanism de citire importă un fișier `.csv`/`.tsv` ca topografie nouă (**Importă topografie…**,
`import_survey` sau `therion-cli import`).

### Dosarul de intrare

Activați **Unelte → Urmărește dosarul de intrare**, iar ThIDE urmărește dosarul `incoming/` din proiect
(creează dosarul; setarea este păstrată în fișierul `.thide/project.json` al proiectului, unde
`incoming.folder` poate numi alt dosar). Configurați sincronizarea telefonului sau descărcările astfel încât
fișierele să ajungă acolo: când un export de topografie a sosit complet, o notificare oferă **Importă…** —
un `.th` deschide [Leagă un fișier de topografie](24-linking-surveys.md) pentru el, un `.svx` Survex
sau un `.dat` Compass este mai întâi convertit și apoi legat, iar un `.gpx` devine un fișier de stații
fixe. O schiță `.th2` sosită singură este doar anunțată: legați mai întâi topografia ei și copiați
schița împreună cu ea. Un `.svx`, `.dat` sau `.gpx` tras și plasat în fereastră urmează același traseu.
Urmărirea este dezactivată până când o activați.

### Un proiect în jurul unei topografii izolate (TopoDroid)

O topografie exportată din TopoDroid (sau orice `.th` izolat, cu un singur bloc `survey`) nu se
compilează singură până nu are un thconfig în jurul ei. **Unelte → Generează proiect din
topografie…** cere fișierul topografiei și construiește acest proiect pentru dumneavoastră; **Unelte →
Generează proiect din fișierul activ** pornește în schimb de la fișierul `.th` deschis în editor (dacă
fișierul activ nu este un `.th`, vă cere unul).

Dialogul este precompletat din fișier: numele proiectului este numele topografiei fără sufixul final
`_YYYY` (TopoDroid denumește adesea topografiile `cave_2025`), iar titlul și o probabilă stație de
intrare sunt preluate din topografie. Dumneavoastră alegeți:

- **Georeferențiere (opțional)** — stația de intrare, sistemul de coordonate (`lat-long`, `UTM35N`,
  `EPSG:4326`, …), cele două coordonate în ordinea sistemului respectiv și altitudinea. Necesară
  pentru KML, shapefile și alte rezultate GIS. Dacă lăsați câmpurile goale, fișierul de legătură primește
  un șablon `fix` comentat, de completat mai târziu.
- **Layout și structură proiect** — un bloc `layout` cu scara hărții și legenda și, opțional, un dosar
  pentru grafică.
- **Ținte de export** — bifați rezultatele pe care trebuie să le producă thconfig-ul: modele 3D (Loch
  `.lox`, Survex `.3d`, KML, shapefile, Compass `.plt`, VRML, DXF, 3DMF), hărți (PDF în plan sau
  profil desfășurat, SVG, XHTML), baza de date SQL sau CSV și o listă a topografiilor.

**Creează proiect** cere apoi dosarul proiectului, copiază topografia în `th/` și scrie un `.th` de
legătură și un thconfig cu exporturile alese. Înainte de a scrie ceva, ThIDE refuză un dosar în care
fișierul de legătură ar suprascrie chiar topografia (dosarul propriu al topografiei), precum și un dosar
care conține deja oricare dintre fișierele pe care le-ar scrie, pe care le și numește. Alegeți un dosar
gol.

## Export din Therion

### Intrări și puncte fixe → GIS

**Unelte → Exportă intrări / puncte fixe** scrie punctele georeferențiate într-un format GIS/GPS:

- **KML** (Google Earth), **GeoJSON** (GIS web), **GPX** (GPS de mână) sau **CSV** (foi de calcul).
  Coordonatele GPX sunt scrise cu cel mult 7 zecimale, câte păstrează și importul GPX, deci un export
  urmat de reimport nu pierde nimic; KML, GeoJSON și CSV folosesc cel mult 6 zecimale (aproximativ 0,1 m).

Foarte util pentru a partaja pozițiile intrărilor, a le reprezenta pe o hartă de bază sau a le încărca
într-un GPS înainte de o ieșire.

### Tabele de date → CSV

**Unelte → Exportă tabel de date** produce exporturi tabelare:

- **Tabel stații** — fiecare stație și datele ei.
- **Tabel vize** — fiecare viză/radiere.
- **Intrări / puncte fixe** — aceleași puncte ca mai sus, sub formă de tabel.

(Puteți folosi și **Export CSV…** direct din majoritatea grilelor din Navigatorul de obiecte și din
filele de analiză.)

### Raport topografic → HTML

**Unelte → Generează raport topografic (HTML)…** construiește un **raport HTML** autonom, ușor de
partajat, al topografiei — o cale rapidă de a publica o prezentare generală fără a compila hărți.
Exporturile de tabele pot fi produse și în HTML/LaTeX, pentru includere în documente. Dintr-un
terminal: `therion-cli report project.thconfig --out report.html`.

### Tot proiectul ca un singur fișier .th

**Unelte → Exportă ca un singur fișier .th…** unește toate topografiile proiectului — fiecare fișier
citit de liniile `source` ale configurației și fiecare `input` din ele — într-un singur fișier `.th`
care conține **o singură topografie cu o singură drumuire**. Este un mod de a da toată peștera cuiva
(sau altui program) ca un singur fișier, sau de a vedea toate datele într-un loc. Fișierele deschise în
editor se citesc așa cum sunt acolo, cu modificările nesalvate.

- **O stație pentru fiecare punct.** Stațiile legate prin `equate` devin o singură stație, cu numele
  celei pe care proiectul o pomenește prima; referințele `punct@topografie` se rezolvă așa cum le
  rezolvă Therion. Numele se pot păstra (unde două topografii folosesc același nume, acele stații
  primesc în față numele topografiei, de ex. `sifon_12`), pot primi mereu în față numele topografiei
  sau se pot numerota 1, 2, 3 …; un prefix opțional se pune în fața fiecărui nume. **Salvează și lista
  cu numele vechi și noi ale stațiilor** scrie un `.names.csv` lângă fișier.
- **Citiri în metri și grade.** Se calculează `units`, `calibrate`, citirile inverse și contoarele
  topofil; vizele de tip diving, cylpolar și cartesian își păstrează stilul; datele intercalate pe stații
  devin rânduri from/to; dimensiunile galeriei (stânga/dreapta/sus/jos) se păstrează.
- **Declinația magnetică.** Declinația fiecărei drumuiri se află ca în Therion: cea declarată de
  drumuire sau de o topografie care o cuprinde (`declination`, `grid-angle`, `survey -declination`),
  altfel câmpul IGRF la data drumuirii și la poziția medie a punctelor fixe; drumuirile fără dată o
  primesc pe cea a celei mai vechi date din proiect. Se adaugă la fiecare citire a busolei, iar fișierul
  scrie `declination 0`, ca să iasă la fel și fără date calendaristice. Comentariul dinaintea fiecărei
  părți a fișierului spune ce declinație s-a folosit. Când punctele fixe sunt într-un sistem de
  coordonate pe care ThIDE nu îl poate așeza pe glob, dați latitudinea și longitudinea peșterii. Un
  proiect fără puncte fixe într-un sistem de coordonate global nu primește declinație după dată (nici
  Therion nu aplică) decât dacă îi dați poziția.
- **Mai puține radieri.** Se poate păstra o parte din radierile fiecărei stații (în %) și/sau cel mult
  un număr pe stație. Se păstrează radierile care acoperă cel mai bine galeria (răspândite în jurul
  stației), nu primele; o radiere care se termină într-o stație cu nume folosită și în altă parte se
  păstrează mereu.
- **De sine stătător.** Cu **Include tot ce îi trebuie fișierului ca să stea singur**, fișierul conține
  și sistemul de coordonate și punctele fixe, intrările și celelalte comentarii și marcaje ale stațiilor
  (continuări, izvoare …), marcajele stațiilor, datele și echipa. Fără această opțiune conține doar
  măsurătorile: vize, radieri, dimensiuni, marcajele vizelor și direcțiile secțiunii desfășurate.
- **Nu se preiau:** desenele (`.th2`), hărțile, suprafețele, datele aduse cu `import` (un `.3d`) și
  alegerile `select` ale configurației. Sistemul de coordonate de ieșire al configurației (`cs`) nu se
  poate scrie într-un `.th`; antetul fișierului îl numește.

Compilat de Therion, fișierul unit dă fiecărei stații poziția pe care o are în proiect (la centimetrul
lui Therion). Dintr-un terminal: `therion-cli flatten project.thconfig --out pestera-unica.th
--standalone --splays 50 --max-splays 4 --names pestera-unica.csv --thconfig unica.thconfig`
(`--thconfig` scrie și o configurație care îl compilează; `therion-cli --help` listează opțiunile).

## Desenare cu Mapiah

Pentru desenul galeriilor din fișierele `.th2`, ThIDE integrează editorul vizual extern **Mapiah**:

1. Deschideți un `.th2` și faceți clic pe **Editează cu Mapiah** în antetul fișierului (sau generați
   mai întâi unul cu **Unelte → Schiță nouă (.th2)…**).
2. Desenați în Mapiah; când **salvați** acolo, ThIDE **reîncarcă** automat fișierul.
3. Dacă Mapiah nu este instalat, ThIDE vă indică pagina lui de descărcare și
   **Setări → Unelte externe**, unde setați calea.

Schițele noi pot fi generate **goale** sau **dintr-o imagine / schiță `.xvi`**, ca să puteți trasa
peste un fundal scanat sau georeferențiat. [Panoul XVI](12-object-browser-and-outline.md#panoul-xvi)
arată la ce schițe fac referire schițele (`scrap`) dumneavoastră.

### Legătura directă cu Mapiah

Când Mapiah este pornit din ThIDE, cele două programe rămân legate cât timp lucrați:

> Legătura necesită Mapiah 1.5.0 sau mai nou. Un Mapiah mai vechi deschide în continuare fișierul, iar ThIDE îl reîncarcă la salvare; doar
> că nu există legătură. După jumătate de minut bara de stare arată **Mapiah: nu s-a legat**; indicația ei
> numește Mapiah-ul pornit de ThIDE, pe care îl puteți schimba în **Setări → Unelte externe**.

- **Selecția vă urmează în ambele sensuri.** Selectați un punct, o linie sau o arie în Mapiah și ThIDE
  arată liniile lor din `.th2`. Mutați cursorul într-un `.th2` deschis în Mapiah și Mapiah selectează
  același element. Puneți cursorul pe o stație dintr-un `.th` și Mapiah selectează punctele de stație
  care o numesc. Un punct de stație ales în Mapiah arată definiția stației în `.th` sau linia
  punctului în `.th2`, după cum ați ales în **Setări → Unelte externe**.
- **Arată în Mapiah** (în meniul de clic dreapta al editorului) aduce Mapiah în față pe elementul de
  sub cursor și deschide schița dacă este nevoie. Pe o stație dintr-un `.th` găsește punctele stației
  în toate schițele proiectului.
- **Evidențieri în Mapiah.** Mapiah marchează:
  - **modificările git**: liniile adăugate, modificate sau șterse față de ultimul commit ori față de
    punctul în care ramura dumneavoastră s-a desprins din ramura implicită. Se actualizează după un
    commit, un pull sau o schimbare de ramură, făcute în ThIDE sau în afara lui. Fiecare indicație spune
    și ce s-a schimbat: opțiunile modificate (de exemplu `-subtype presumed` → `-subtype pit`), „Formă
    modificată” când s-au mutat doar punctele unei linii, prima linie a ce s-a șters sau, altfel, primele
    linii vechi și noi. ThIDE compară schița element cu element, așa că un punct, o linie sau o arie
    care doar și-a schimbat locul în fișier (Mapiah rescrie fișierul când se schimbă ordinea de desenare)
    nu apare ca șters și adăugat: primește o evidențiere neutră care spune „Ordinea de desenare s-a
    schimbat”. Cu o versiune de Mapiah care acceptă acest lucru, punctele, liniile și ariile șterse sunt
    desenate acolo unde erau, ca contururi gri întrerupte, iar elementele reordonate și stațiile mutate au
    culori proprii. Apar numai după ce git este permis pentru proiect (**Permite git aici**, vedeți
    [Git](26-git.md));
  - **stațiile mutate de datele topografice**: când datele centreline s-au schimbat față de aceeași bază
    (o viză măsurată din nou, un `fix` sau un `equate` nou), punctele de stație a căror stație se află
    acum în alt loc primesc un avertisment, de exemplu „1.12 s-a mutat cu 0.42 m față de ultimul commit
    — acest scrap se va deforma”: Therion potrivește fiecare scrap pe stațiile lui, așa că desenul din
    jurul acelui punct va fi întins. Distanțele sunt cele din [raportul *Ce s-a
    schimbat*](26-git.md#ce-s-a-schimbat), cu pragul lui ([Setări → Git](26-git.md#setări--git),
    implicit 0,05 m); cât timp topografia are erori de sintaxă nu apare nimic. Apar și dispar odată cu
    **Arată modificările git**;
  - **verificările stațiilor**: un punct de stație a cărui stație nu este definită în proiect (o
    eroare), unul echivalat cu alte stații prin `equate` (indicația le numește), o stație fixă și un
    nume care corespunde la mai multe stații fără să precizeze care;
  - **diagnosticele**: erorile și avertismentele găsite de ThIDE în schiță.
- **Salvarea.** Când salvați în Mapiah, ThIDE reîncarcă fișierul și reîmprospătează evidențierile.
  Înainte ca ThIDE să scrie un `.th2` care are modificări nesalvate în Mapiah (o salvare, o
  redenumire, o refactorizare), vă întreabă; după ce scrie un `.th2` deschis în Mapiah, Mapiah îl
  reîncarcă.

Bara de stare arată **Mapiah: legat** sau **Mapiah: nelegat**. Faceți clic pe ea sau deschideți
**Unelte → Legătura cu Mapiah** ca să porniți sau să opriți **Urmărește selecția**, **Arată
modificările git**, **Arată verificările stațiilor** și **Arată diagnosticele**, ca să alegeți față de
ce se compară modificările git (**Ultimul commit (HEAD)**, **Punctul de ramificare (ramura
implicită)** sau **Ramură sau commit…**), ca să **Aduceți Mapiah în față** sau ca să **Deconectați**. Cât timp este legat,
**Editează cu Mapiah** deschide fișierul în Mapiah-ul legat în loc să pornească altul.

Ca să parcurgeți modificările git ale schiței afișate de Mapiah, folosiți **Unelte → Legătura cu
Mapiah → Modificarea următoare în Mapiah** și **Modificarea anterioară în Mapiah** (și în paleta de
comenzi) sau apăsați **Alt+F5** și **Shift+Alt+F5**. Fiecare arată în Mapiah modificarea următoare sau
anterioară, pornind de la linia selectată ultima dată sau arătată ultima dată de ThIDE, și după ultima
trece la capătul celălalt. Bara de stare spune care este, de exemplu „Modificarea git 3 / 11”; tastele se
pot schimba în Setări → Scurtături tastatură. În [Git](26-git.md), **Arată modificările în
Mapiah** pe un fișier `.th2` modificat îl deschide în Mapiah, pornește **Arată modificările git** dacă era
oprit și arată prima modificare.

**Ramură sau commit…** deschide lista ramurilor locale și la distanță și un câmp pentru orice ramură,
etichetă sau id de commit; git trebuie să recunoască ce scrieți, altfel dialogul spune că nu e valid.
Descrierile din Mapiah spun apoi „față de” acea referință, iar evidențierile o urmăresc când se mută.
Dacă referința este ștearsă, evidențierile git dispar, iar bara de stare spune că baza git lipsește;
la următoarea alegere, câmpul pornește de la `HEAD`.

Legătura este pornită implicit; o puteți opri cu **Leagă ThIDE și Mapiah (selecție și evidențieri în
timp real)** din [Setări → Unelte externe](19-settings-and-preferences.md#legătura-directă-cu-mapiah).
Funcționează doar pe calculatorul dumneavoastră (`127.0.0.1`) și numai Mapiah-ul pornit de ThIDE se
poate conecta la ea. Un Mapiah deschis de dumneavoastră nu este legat și rămâne cum este: ThIDE pornește
alături propriul Mapiah legat.

## Sisteme de coordonate

Georeferențierea în Therion folosește sisteme de coordonate (coduri EPSG / sisteme denumite). ThIDE le
validează pe cele pe care le folosiți și poate converti pentru dumneavoastră între lat/long WGS84 și
UTM — consultați [Calculatoare și convertoare](18-calculators.md). Sistemele de coordonate necunoscute
sunt semnalate ca diagnostice (`TH0043`).

---

Următorul: [Calculatoare și convertoare →](18-calculators.md)
