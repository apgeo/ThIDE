# 25. Proiecte ținute în git

> [← Înapoi la pagina principală a Ghidului utilizatorului](README.md) · [Pagina principală a proiectului ThIDE](../../../README.md)

Multe cluburi țin un proiect de peșteră într-un depozit [git](https://git-scm.com), ca topografiile
tuturor să ajungă într-un singur loc, cu tot istoricul. Când dosarul pe care îl deschideți se află
într-un depozit git, ThIDE arată ramura pe care sunteți, fișierele modificate de la ultimul commit și
ce anume s-a schimbat în fiecare.

Această versiune **doar arată**. Nu face commit, pull sau push: faceți-le cu git într-un terminal
sau cu alt program git, iar ThIDE preia rezultatul în câteva clipe.

---

## De ce aveți nevoie

- **De git.** Pe Linux și macOS este de obicei deja instalat. Pe Windows, instalați
  [Git for Windows](https://git-scm.com/downloads). ThIDE are nevoie de git 2.25 sau mai nou.
  Pagina de bun venit listează git alături de celelalte unelte, cu versiunea lui sau *nedetectat*.
  Dacă git este instalat într-un loc unde ThIDE nu caută, indicați calea lui în
  **Setări → Unelte externe**.
- Pe macOS, ThIDE folosește întâi git-ul din Homebrew. `/usr/bin/git` al Apple este folosit doar
  după ce sunt instalate uneltele de dezvoltare din linia de comandă (`xcode-select --install`),
  ca ThIDE să nu facă niciodată macOS să deschidă fereastra „instalați uneltele”.

## Permisiunea pentru git într-un dosar

Git pornit într-un depozit rulează și programele numite în setările proprii ale depozitului (în
`.git/config`). Un depozit descărcat de undeva ar putea numi acolo orice. De aceea ThIDE **nu
rulează deloc git** într-un dosar până nu îi permiteți:

1. Deschideți dosarul proiectului. Dacă se află într-un depozit git, bara de stare arată
   **Permite git aici** la capătul din stânga.
2. Faceți clic pe el, citiți întrebarea și alegeți **Permite git**.

ThIDE ține minte răspunsul pentru acel dosar (în același fișier `trust.json` care păstrează
răspunsurile „acordă încredere dosarului”). Permisiunea pentru git **nu** acordă încredere
hook-urilor, sarcinilor sau macro-urilor din `.thide` ale proiectului: ele cer în continuare
permisiune separat, prima dată când ar rula.

## Bara de stare

După ce git este permis, capătul din stânga al barei de stare arată ramura și cum stă ea față de
ramura din amonte:

| Afișat | Înseamnă |
|---|---|
| `main ↑2 ↓1` | Pe ramura `main`; 2 commituri de aici nu sunt încă în amonte, iar amontele are 1 pe care nu îl aveți (după ultimul fetch). |
| `main` | Nu este setată o ramură din amonte (o spune și indicația). |
| `detașat la 1a2b3c4` | Nu este scoasă nicio ramură, doar un commit. |
| `… · Îmbinare` | O îmbinare (sau un rebase, cherry-pick, revert) pornită în afara ThIDE nu este încheiată. |
| `2 în conflict` (roșu) | Fișiere cu conflicte de îmbinare. |

Un clic deschide panoul Control versiuni. Țineți mouse-ul deasupra pentru detalii.

## Culori și litere în Explorator

Fiecare fișier din Exploratorul spațiului de lucru primește o culoare și o literă, ca în VS Code.
Litera înseamnă același lucru în orice temă, așa că nu culoarea este singurul indiciu:

| Stare | Literă | Culoare |
|---|---|---|
| Nemodificat de la ultimul commit | — | normală |
| Modificat | M | chihlimbar |
| Adăugat (nou și pregătit pentru commit) | A | verde |
| Nou, încă neadăugat în git | U | verde |
| Șters | D | roșu, tăiat |
| Redenumit | R | verde |
| În conflict | ! | roșu |
| Ignorat prin `.gitignore` | — | estompat |

Un dosar ia culoarea celui mai urgent fișier din el (conflict, apoi modificat, apoi nou) și arată un
punct. Filele deschise din editor folosesc aceeași culoare ca numele fișierului.

Vederea se reîmprospătează singură când se schimbă fișiere pe disc, când se schimbă fișierele proprii
ale lui git (un commit, un checkout sau un fetch făcut într-un terminal) și când reveniți în
fereastra ThIDE.

## Panoul Control versiuni

Îl deschideți cu **Vizualizare → Control versiuni**, din paleta de comenzi (*Afișează Controlul
versiunilor*) sau cu un clic pe ramura din bara de stare. Arată:

- ramura, ↑înainte ↓în urmă și dosarul depozitului;
- o notă când o îmbinare sau un rebase pornit în altă parte este încă în desfășurare (încheiați-l
  sau anulați-l într-un terminal);
- fișierele modificate, în cel mult trei grupuri:
  - **Conflicte**;
  - **Modificări în proiect**: fișiere din dosarul deschis;
  - **Alte modificări în acest depozit**: când depozitul cuprinde mai mult decât proiectul (de
    exemplu un depozit pentru o întreagă zonă carstică), modificările din afara dosarului deschis
    sunt listate aici.

Fiecare rând are **Deschide** și **Compară cu ultimul commit**. Un dublu clic pe rând îl compară
(sau îl deschide, pentru un fișier nou). Butonul de reîmprospătare de sus citește din nou starea.

## Compară cu ultimul commit

**Compară cu ultimul commit** pune fișierul așa cum era în ultimul commit lângă fișierul așa cum
este acum, unul lângă altul, cu liniile schimbate evidențiate. Dacă fișierul este deschis, partea
dreaptă este textul din editor, cu tot cu modificările nesalvate. Fișierele Therion mai vechi nu sunt
adesea UTF-8; versiunea din ultimul commit este citită cu aceeași detectare a codificării pe care o
folosește editorul, așa că numele cu diacritice ies corect.

Comanda se găsește în meniul de clic dreapta al Exploratorului, pe fiecare rând al panoului Control
versiuni, în meniul de clic dreapta al filei din editor și în paleta de comenzi, pentru fișierul
activ. Este oferită pentru fișierele pe care ultimul commit le are: modificate, redenumite, șterse
sau în conflict.

## Când nu se arată ceva

- *Nimic legat de git*: dosarul nu se află într-un depozit git.
- *git negăsit*: instalați git sau indicați calea lui în **Setări → Unelte externe**.
- *git prea vechi*: actualizați git la 2.25 sau mai nou.
- *eroare git*: git a refuzat, iar panoul arată mesajul lui cuvânt cu cuvânt. Unul frecvent pe un
  disc partajat sau copiat este *detected dubious ownership*; mesajul lui git spune ce comandă
  `git config` face dosarul sigur.
