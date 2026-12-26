# 2. Instalare și configurare

> [← Înapoi la pagina principală a Ghidului utilizatorului](README.md)

Această pagină vă ajută să porniți ThIDE și să-l conectați la uneltele externe pe care le pilotează.

## 1. Cerințe preliminare

| Cerință | De ce | Note |
|---|---|---|
| **SDK .NET 10** (`10.0.x`), doar pentru compilarea din sursă | ThIDE este o aplicație .NET 10 | Versiunile împachetate includ propriul runtime .NET: nu trebuie instalat nimic. |
| **Lanțul de unelte Therion** (`therion`) | Compilarea peșterilor | Nu este inclus. Instalați-l de pe [site-ul Therion](https://therion.speleo.sk/); pe Windows, ThIDE îl poate [instala și actualiza](19-settings-and-preferences.md#actualizări-therion). ThIDE vizează **v6.4.2**. |
| **Un motor web al platformei** | Vizualizatorul 3D încorporat și graficul 3D structural | Windows: WebView2 (deja prezent pe Windows 11 / Edge modern). macOS: WKWebView (integrat). Linux: WebKitGTK — `apt install libwebkit2gtk-4.1-0`. |

Programe însoțitoare opționale pe care ThIDE le poate lansa dacă sunt prezente:

- **Loch** și/sau **Aven** — vizualizatoare externe 3D/2D pentru modelele compilate.
- **Survex** — furnizează uneltele `dump3d` și `extend` (vezi [Compilare și rezultate](10-compiling-and-output.md)).
- **Mapiah** — un editor vizual de schițe `.th2` căruia ThIDE îi poate preda fișierele. ThIDE găsește Flatpak-ul
  oficial, o instalare de sistem, iar pe Linux și un AppImage din versiunile publicate, păstrat în
  `~/Applications` sau `~/.local/bin` (pe cel mai nou, dacă sunt mai multe).

## 2. Obținerea ThIDE

- **Dintr-o versiune publicată:** despachetați-o sau instalați-o și lansați executabilul `ThIDE`.
- **Din sursă:**

  ```sh
  git clone <your-fork-url> ThIDE
  cd ThIDE
  dotnet restore ThIDE.sln
  # -m:1 este obligatoriu: soluția completă poate epuiza memoria la build-uri paralele.
  dotnet build ThIDE.sln -m:1 -c Release
  dotnet run --project ThIDE
  ```

## 3. Prima lansare

La prima lansare veți vedea pagina **Bun venit**. De aici puteți crea un fișier nou, puteți deschide un
fișier, un `thconfig` sau un dosar existent, puteți sări la elementele recente, puteți ajunge la setările
uneltelor externe sau puteți deschide Cartea Therion. (O puteți redeschide oricând cu
**Vizualizare → Bun venit** și puteți debifa „Afișează această pagină la pornire”.)

> **Linux: dacă ThIDE se închide singur la câteva secunde după prima pornire.** ThIDE 0.5.0-alpha.1
> și versiunile anterioare se puteau opri la prima pornire pe un sistem al cărui cache de fonturi nu
> fusese încă construit (un cont de utilizator nou, o instalare proaspătă, un container); pornit
> dintr-un terminal, afișează mesajul `free(): invalid pointer`. Versiunile ulterioare evită
> această problemă. Dacă vi se întâmplă, construiți o dată cache-ul de fonturi și porniți din nou
> ThIDE:
>
> ```sh
> fc-cache -f
> ```

## 4. Indicați-i lui ThIDE uneltele externe

ThIDE detectează automat uneltele aflate în `PATH` și în locațiile obișnuite de instalare, dar puteți seta
și căi explicite:

1. Deschideți fereastra Setări (**Setări → Preferințe…** sau Ctrl+,) și mergeți la pagina
   **Unelte externe**. Acest ghid scrie asta sub forma **Setări → Unelte externe**: *Setări* este
   fereastra, cuvintele de după săgeată sunt paginile ei și, cu încă o săgeată, un control de pe pagină.
2. Fiecare rând arată unealta, dacă a fost detectată (**Detectat**), versiunea ei (**Versiune**) și sursa
   detectării (**Sursă**). Folosiți coloana **Suprascriere** pentru a indica un anumit executabil și
   **Testează** pentru a confirma că acesta rulează.

Dacă o unealtă lipsește când încercați să o folosiți, ThIDE vă spune care este și unde o setați (de
exemplu, dialogul „Mapiah nu a fost găsit” trimite direct la această pagină de setări).

> ThIDE lansează Therion, Loch, Aven și Mapiah ca **programe separate**, prin linia de comandă — nu
> le încorporează codul și nu se leagă de el. Vezi [Unelte externe și licențiere](../../usage.md#external-tools).

## 5. Opțional: asocieri de fișiere

Pentru ca fișierele Therion să se deschidă în ThIDE când faceți dublu clic pe ele în managerul de fișiere,
folosiți **Setări → Asocieri de fișiere** și faceți clic pe **Asociază** (sau **Asociază toate**). Asocierea se
face per utilizator și nu necesită drepturi de administrator. Detalii și note despre platforme:
[docs/file-association.md](../../file-association.md).

## 6. Unde își stochează ThIDE setările

Setările utilizatorului și starea fiecărui proiect se află în **dosarul de setări al ThIDE**, în dosarul
de date ale aplicațiilor pe care platforma dumneavoastră îl rezervă fiecărui utilizator:

| Platformă | Dosarul de setări |
|---|---|
| Windows | `%AppData%\ThIDE` |
| Linux | `~/.config/ThIDE` (sub `$XDG_CONFIG_HOME`, când această variabilă este setată) |
| macOS | dosarul de date ale aplicațiilor pe care .NET îl raportează pentru utilizatorul dumneavoastră — panoul care vă cere să puneți un fișier acolo (modelul de declinație, pluginurile) indică exact calea |

Acesta conține preferințele, scurtăturile de tastatură, tema și limba, indexul de simboluri și cache-ul
analizei sintactice, copiile de recuperare după o închidere neașteptată, pluginurile și fișierele însoțitoare ale
fiecărui proiect (piste, metadate). Rareori aveți nevoie să umblați direct în acest dosar, dar în el vă cer
câteva funcționalități (modelul de declinație, pluginurile) să puneți fișiere. Celelalte pagini ale
acestui ghid îl numesc *dosarul de setări*.

---

Următorul: [Primii pași: prima sesiune →](03-getting-started.md)
