# 11. Vizualizatoarele: hărți, 3D și previzualizarea drumuirii

> [← Înapoi la pagina principală a Ghidului utilizatorului](README.md)

ThIDE are trei moduri de a vă *vedea* peștera fără să părăsiți aplicația. Două arată rezultate
**compilate** (Vizualizatorul de hărți și Vizualizatorul 3D); unul arată o **previzualizare în timp
real**, direct din model, fără nicio compilare (Previzualizarea drumuirii). Toate trei sunt panouri
andocabile din meniul **Vizualizare** și fiecare poate fi activat/dezactivat din **Setări → Vizualizare**.

---

## Vizualizatorul de hărți

Un vizualizator integrat în aplicație pentru **hărțile 2D** compilate — **PNG, SVG și PDF**. Îl deschideți
din **Vizualizare → Vizualizator hărți** (sau din Paleta de comenzi → *Comută Vizualizatorul de hărți*).

**Încărcarea unei hărți**

- **Deschide…** încarcă direct orice fișier PNG/SVG/PDF.
- **Selectorul de rezultate** listează hărțile declarate de thconfig-ul activ prin `export map` care există
  pe disc — alegeți una pentru a o afișa.
- **Afișare automată:** cu opțiunea *Afișează automat harta randată după o compilare* (sau *…prima hartă
  la deschiderea spațiului de lucru*) activată, ThIDE deschide singur prima hartă potrivită. O setare
  „Deschidere automată” stabilită pentru un anumit fișier poate impune o anumită hartă.

**Deplasarea pe hartă**

- **Zoom** cu butoanele `–` / `+` sau cu **Ctrl+rotița mouse-ului**; **100%** readuce zoomul la 100%; **Încadrează**
  micșorează harta ca să încapă în fereastră (nu o mărește niciodată peste 100%).
- **Navigarea între paginile PDF** (**◀ / ▶**) apare pentru PDF-urile cu mai multe pagini.
- **Reîmprospătează** randează din nou harta (de ex. după o recompilare). Randarea se face în afara firului de
  execuție al interfeței, așa că un PDF mare nu blochează aplicația — cât timp lucrează se afișează un
  indicator de activitate.
- Butoanele **Ecran complet**, **desprindere pe alt monitor** și **mutare în panoul central** se află în
  colțul din dreapta sus al panoului, deasupra butoanelor din bara de instrumente.
- Subsolul arată numele fișierului, pagina, procentul de zoom, dimensiunea fișierului și ora ultimei
  modificări.

> Preferați ca PDF-urile pe care faceți clic să se deschidă aici și nu într-o aplicație externă? Activați
> *Deschide PDF-urile pe care faceți clic în vizualizatorul intern* în
> [Setări → Vizualizare](19-settings-and-preferences.md#vizualizare).

---

## Vizualizatorul 3D

Un **vizualizator de modele 3D încorporat**, care randează modelele de peșteră compilate `.lox` / `.3d`
direct în ThIDE folosind [CaveView.js](https://github.com/apgeo/CaveView.js) în motorul web nativ al
sistemului de operare (fără un browser inclus). Îl deschideți din **Vizualizare → Vizualizator 3D**.

> **Dezactivat implicit.** Activați *Vizualizator 3D încorporat* (și, opțional, *Afișează automat modelul
> 3D după o compilare*) în **Setări → Vizualizare**. Are nevoie de un motor web al platformei — consultați
> [Instalare](02-installation-and-setup.md#1-cerințe-preliminare).

**Încărcarea unui model**

- Lista derulantă **Model** cuprinde fiecare model produs de thconfig-ul activ (fiecare `export model` al
  cărui rezultat este un `.lox`/`.3d`), plus orice astfel de fișier aflat lângă thconfig; țintele
  necompilate apar cu *„— necompilat”*.
- **Deschide…** încarcă direct orice `.lox`/`.3d`. După o compilare, cel mai nou model se încarcă automat
  când afișarea automată este activată (`.lox` are prioritate față de `.3d`).
- Un model mai vechi decât sursele sale este marcat ca **învechit** — recompilați pentru a-l reîmprospăta.
- Etichetele proprii ale vizualizatorului (panourile sale și textele din HUD) urmează limba aplicației: la
  schimbarea limbii, vizualizatorul se reîncarcă cu același model.

**Comenzi** (aceleași ca în galeriile publice CaveView): **orientare** (Plan / profil N·E·S·V), **cameră**
(Perspectivă / Ortografică) și comutatoare pentru elemente — **Pereți, Radieri, Suprafață, Stații,
Etichete, Nume, Cutie** (cutia de încadrare), **Rotire automată, Lumină, HUD** și **Meniu** (bara laterală
proprie a CaveView). **Colorează după:** Înălțime · Topografie · Lungime · Înclinare · Simplu. **Resetează
vederea** reîncadrează modelul; **↺ Implicite** readuce toate comutatoarele la valorile implicite; **Ecran
complet** deschide vizualizatorul într-o fereastră proprie, cu aceeași bară de instrumente (**Ieși din
ecran complet** sau Esc vă scoate din acest mod). Imaginea unui vizualizator desprins urmează fereastra
acestuia. Butoanele **DevTools** și de adresă web, destinate dezvoltatorilor, rămân ascunse dacă nu
activați **Setări → Depanare → Activează instrumentele de dezvoltare web**.

**Două vizualizatoare.** **Setări → Vizualizare → Vizualizator 3D** alege ce desenează modelul: *CaveView*
(implicit) sau *LochViewer (nou)*, un vizualizator mai nou construit pe aceleași cititoare de fișiere.
Panoul, bara sa de instrumente și clicul către sursă funcționează la fel cu amândouă; la schimbare, panoul
se reîncarcă cu același model. Cu LochViewer, o comandă pe care acesta nu o poate face este dezactivată
(**Lumină**: nu are teren), *Arată „Până la” în vizualizarea 3D* pe un rând de radiere marchează stația, nu
capătul radierii (linia de stare o spune), iar **🌍 Pagină web…** scrie în continuare o pagină CaveView.
**⧉ Vizualizator complet** (doar LochViewer) deschide modelul în interfața completă a LochViewer — cu
panourile, barele de instrumente și ecranul complet ale acestuia — într-o fereastră separată, cu vederea pe
care o arată panoul, cu aceleași straturi și culori și cu stația marcată; un clic pe o stație acolo duce și
editorul la sursa ei.

**Funcția cea mai valoroasă — clic către sursă**

- **Faceți clic pe o stație** în vederea 3D pentru ca editorul să sară la locul în care este declarată
  stația în sursa `.th`.
- În sens invers, **Arată în vizualizarea 3D** — din meniul de clic dreapta al unei stații (sau al
  câmpului *De la*/*Până la* al unei vize) în tabelul „Măsurători”, ori din cardul informativ sau meniul de
  clic dreapta al unei stații sau al unei referințe la o topografie în editor — vă duce acolo și marchează
  stația cu o **cruce de vizare** care o urmărește (o topografie este încadrată în întregime). Comutatorul **🔍 Apropiere** din bara de instrumente 3D alege
  între apropierea imaginii de stație și doar centrarea ei. Pe un rând de **radiere**, *Arată „Până la” în vizualizarea 3D*
  marchează capătul acelei radieri.

**Partajarea modelului — 🌍 Pagină web…**

Exportă modelul încărcat ca pagină web de sine stătătoare: un dosar cu `index.html`, vizualizatorul și
modelul, de pus pe orice server web (sau, cu *funcționează și deschisă direct de pe disc*, de deschis prin
dublu-clic). Poate lista intrările peșterii și stațiile cu comentarii ca locuri spre care să zburați, iar
linkurile de forma `index.html#station=cave.12` o deschid direct la o anumită stație.

Pentru referința detaliată (cum asociază stațiile cu sursa, cerințe, soluții de rezervă), consultați
**[docs/3d-viewer.md](../../3d-viewer.md)**.

---

## Previzualizarea drumuirii

O **schiță în timp real, în plan/elevație, a drumuirilor dumneavoastră**, desenată direct din graful de
obiecte — fără compilare. O deschideți din **Vizualizare → Previzualizare drumuire**. Este cel mai rapid
mod de a vedea, în timp ce tastați, dacă datele au sens din punct de vedere geometric. (Activați
*Previzualizare drumuire* în **Setări → Vizualizare**.)

**Vederi**

- **Plan** (privire de sus, nordul în sus), un **profil proiectat** după **N / E / S / V** sau un azimut
  **Personalizat** ales cu un cursor (0–359°).

**Ce se afișează**

| Comutator | Efect |
|---|---|
| **Radieri** (ca linii) | Arată vizele spre pereți — ca linii estompate sau doar punctele de la capătul îndepărtat. |
| **Etichete** / survey.station | Un nume la fiecare stație, opțional calificat cu topografia sa. |
| **Stații** | Punctul de la fiecare stație. |
| **Joncțiuni** | Marcaje pe care se poate face clic, acolo unde topografiile sunt îmbinate prin `equate`. |
| **Legendă** | Lista de vizibilitate — treceți cu mouse-ul peste un rând pentru a localiza acel grup. |
| **Separă** | Distribuie porțiunile deconectate într-o grilă, în loc să le stivuiască la origine. |

**Culoare** — **Niciuna**, **Topografie**, **Fișier** sau **Componentă**. Colorarea **după Componentă** este
modul rapid de a găsi porțiunile deconectate: tot ce este stivuit la origine (sau stă separat) nu este
legat de rețeaua principală. Rândul **Grupuri** (toate / niciunul / inversează / **principal**) vă permite
să afișați/ascundeți porțiunile individual.

În culise, previzualizarea unește stațiile echivalate prin `equate`, se ancorează în punctele `fix` și
tratează echivalările între fișiere și cele calificate cu `@` — astfel încât reflectă felul în care se
îmbină efectiv peștera. Rămâne totuși de **calitate de previzualizare** (fără compensarea buclelor);
compilați cu Therion pentru harta compensată.

---

Următorul: [Navigator obiecte și Structura documentului →](12-object-browser-and-outline.md)
