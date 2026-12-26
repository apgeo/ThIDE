# 27. Istoricul local

> [← Înapoi la pagina principală a Ghidului utilizatorului](README.md) · [Pagina principală a proiectului ThIDE](../../../README.md)

ThIDE poate păstra singur, pe calculatorul dumneavoastră, versiunile anterioare ale fișierelor din
proiect, la fiecare salvare. Când o modificare a ieșit prost, un fișier a fost șters sau o aducere din git (pull) a
înlocuit ceva ce nu era încă într-un commit, puteți vedea versiunile anterioare, le puteți compara și
puteți readuce una. Funcționează în orice proiect, cu sau fără [git](26-git.md).

**Este oprit până când îl porniți**: pentru proiectul deschis, cu **Pornește pentru acest proiect** din
**Fișier → Istoric local…**, sau pentru toate proiectele, din [Setări → Istoric
local](#setări-și-ștergere). Se păstrează doar ce se modifică după aceea.

> **Ce se păstrează și unde.** Versiunile sunt copii complete ale fișierelor topografice, **inclusiv
> coordonate și note**. Sunt păstrate în afara proiectului, în dosarul de date al ThIDE din contul
> dumneavoastră de utilizator, necriptate. Nu ajung niciodată într-un commit, într-o sincronizare sau
> într-o arhivă a proiectului și rămân pe calculator după ce ștergeți sau mutați proiectul, până când
> devin prea vechi sau [le ștergeți](#setări-și-ștergere). Țineți cont de asta pe un calculator
> împrumutat sau folosit de mai mulți.

Istoricul local este o plasă de siguranță, nu o copie de rezervă: se află pe același disc cu proiectul.
Păstrați copii ale datelor topografice și în altă parte.

---

## Versiunile unui fișier

Deschideți fișierul și alegeți **Fișier → Istoric local…**. Aceeași comandă se găsește în meniul
contextual al editorului, al filei și al unui fișier din Exploratorul spațiului de lucru, precum și în
paleta de comenzi (**Ctrl+Shift+P**).

Fereastra arată versiunile, cele mai noi primele, cu data și ora, ce s-a întâmplat (*Salvat*, *Înainte ca
git să îl modifice*, *Modificat de asistent*, *Modificat de alt program*…) și dimensiunea. **Fișierul acum** marchează versiunea pe care
o are fișierul de pe disc. O linie care începe cu *Înainte* arată ce a găsit ThIDE în fișier înainte de acea
modificare, de exemplu o editare făcută în alt program. Fereastra poate rămâne deschisă: o salvare nouă
apare în ea.

- **Compară cu versiunea curentă** arată versiunea selectată alături de fișierul așa cum este acum, cu
  tot cu modificările nesalvate, în fereastra de diferențe. Partea dreaptă poate fi editată acolo.
- **Compară cele două selectate** compară două versiuni între ele: selectați-o pe a doua cu Ctrl+clic.
- **Restaurează** readuce versiunea selectată, octet cu octet, cu codarea și sfârșiturile de linie
  originale. Conținutul actual al fișierului este păstrat mai întâi ca versiune, deci restaurarea poate
  fi anulată: restaurați versiunea de sub ea. Dacă fișierul este deschis cu modificări nesalvate, ThIDE
  întreabă înainte și păstrează și acel text ca versiune. Dacă conținutul actual nu poate fi păstrat, de
  exemplu pentru că discul este plin, nu se restaurează nimic.

Fișierele care nu sunt text (o schiță scanată) pot fi restaurate, dar nu comparate.

## Readucerea unui fișier șters sau redenumit

**Fișier → Fișiere șterse sau redenumite…** arată fișierele proiectului deschis care au versiuni și nu mai
există. Comanda este și în meniul contextual al unui dosar din Exploratorul spațiului de lucru. Fiecare
linie spune de când lipsește fișierul, dacă l-a șters ThIDE sau git, și data ultimei versiuni. Dacă alt
fișier al proiectului are acum exact același conținut, linia îl numește: fișierul a fost probabil
redenumit sau mutat.

**Readu fișierul** scrie ultima versiune la locul vechi și o deschide. **Arată versiunile…** le arată pe
cele anterioare.

## Ce se păstrează

| | |
|---|---|
| **Fiecare salvare din ThIDE** | Salvează, Salvează tot, Salvează ca, salvările automate. Prima dată, și ce era în fișier înainte. |
| **Uneltele care modifică fișiere** | Redenumirea, Înlocuiește în fișiere, formatarea tuturor fișierelor, renumerotarea, legarea unui fișier de topografie, corecturile, importurile, anularea modificării din mai multe fișiere. |
| **Asistentul** | Fiecare modificare pe care o face și fișierul dinaintea ei. |
| **Git, când este pornit de ThIDE** | Renunțarea la modificări, aducerea (pull) și sincronizarea, îmbinarea, schimbarea ramurii, punerea deoparte: fișierele cu modificări care nu erau într-un commit și fișierele Therion dinainte și de după. |
| **Ștergerile din Exploratorul spațiului de lucru** | Fișierul sau fișierele din dosar, înainte să dispară. |
| **Schițele (`.th2`) editate în alt program** | O schiță din proiectul deschis, de fiecare dată când o salvează Mapiah sau alt editor cât timp ThIDE este deschis; și ce era în ea înainte să o deschidă **Editează cu Mapiah**. |
| **Exporturile** | Doar fișierul peste care scrie un export. |

Același conținut se păstrează o singură dată, comprimat, iar o salvare fără modificări nu adaugă nimic.

**Nu se păstrează:**

- Modificările făcute de **alte programe** (alt editor, git într-un terminal, hook-urile și sarcinile
  dumneavoastră) în alte fișiere decât schițele, în momentul în care le fac. Versiunea găsită de ThIDE este păstrată atunci
  când ThIDE scrie din nou fișierul.
- **Fișierele generate de Therion**: `.lox`, `.3d`, `.pdf`, `.svg`, jurnalele și altele asemenea.
- Fișierele peste limita de dimensiune, dosarul propriu al git și fișierele temporare.
- Fișierele din afara dosarului proiectului, cu excepția surselor Therion (`.th`, `.th2`, `.thconfig`)
  pe care le editați în ThIDE.
- Copiile doar pentru citire ale unui proiect, deschise dintr-o etichetă.

Păstrarea versiunilor nu întârzie și nu împiedică niciodată o salvare. Dacă o versiune nu poate fi scrisă
(discul este aproape plin, dosarul nu permite scrierea), fișierul este salvat ca de obicei, iar ThIDE vă
anunță o singură dată; motivul apare în **Setări → Istoric local**. Două ferestre ThIDE cu același proiect
folosesc același istoric.

## Setări și ștergere

**Setări → Istoric local**:

| Setare | Implicit |
|---|---|
| **Păstrează versiuni ale fișierelor din toate proiectele, la fiecare salvare** | Oprit. O oprire ulterioară păstrează versiunile existente; ele pot fi văzute și restaurate până când devin prea vechi. |
| **Pentru proiectul deschis** | *Ca mai sus*; sau *Păstrează versiuni* ori *Nu păstra versiuni* pentru acest proiect, indiferent de celelalte. |
| **Păstrează versiunile (zile)** | 30 |
| **Spațiu pentru toate proiectele la un loc (MB)** | 500 |
| **Omite fișierele mai mari de (MB)** | 10 |

Versiunile mai vechi decât limita sunt șterse, inclusiv cea mai nouă a unui fișier. Peste limita de
spațiu se șterg întâi cele mai vechi versiuni, indiferent de proiect; ultima versiune a unui fișier șters
se șterge după celelalte, iar cea mai nouă versiune a unui fișier care încă există rămâne până când devine
prea veche.

Pagina arată și dosarul, spațiul ocupat și două butoane, care întreabă înainte:

- **Șterge istoricul local al acestui proiect…** șterge toate versiunile fișierelor din proiectul deschis.
- **Șterge istoricul local al tuturor proiectelor…** șterge tot.

Fișierele dumneavoastră nu sunt atinse. Ștergerea versiunilor nu poate fi anulată.

---

Următorul: [Despre acest ghid →](about-this-guide.md)
