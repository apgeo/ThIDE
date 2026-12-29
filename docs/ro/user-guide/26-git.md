# 26. Proiecte ținute în git

> [← Înapoi la pagina principală a Ghidului utilizatorului](README.md) · [Pagina principală a proiectului ThIDE](../../../README.md)

Multe cluburi țin un proiect de peșteră într-un depozit [git](https://git-scm.com), ca topografiile
tuturor să ajungă într-un singur loc, cu tot istoricul. Copia comună poate fi la un serviciu de
găzduire (GitHub, GitLab, Gitea, Bitbucket), pe un server al clubului accesat prin SSH sau într-un
dosar: un stick USB, o unitate de rețea, laptopul unei expediții. O tabără fără internet se poate
sincroniza între laptopuri și poate trimite totul mai departe când revine online.

ThIDE arată ramura pe care sunteți, fișierele modificate de la ultimul commit și ce anume s-a
schimbat în fiecare, și vă împarte munca cu ceilalți printr-un singur buton, **Sincronizează**.
Pentru lucrul de zi cu zi nu aveți nevoie de terminal; dacă folosiți deja git într-unul, ThIDE vă
respectă setările (nume, asistenți de credențiale, configurația SSH) și nu atinge nimic din ce nu a
pornit el.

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

Un dosar pe care ThIDE l-a clonat sau l-a pus singur în git este permis fără întrebare, pentru că
`.git/config` al lui vine de la ThIDE. Lista dosarelor permise este în **Setări → Git**, de unde
fiecare poate fi eliminat.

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
| `… · offline` | Depozitul la distanță nu a putut fi contactat la ultimul fetch sau push. Munca dumneavoastră este în siguranță în commiturile locale; sincronizați din nou când reveniți online. Indicația arată mesajul lui git. |

Un clic deschide meniul ramurilor: treceți pe altă ramură, faceți una nouă, vedeți toate ramurile
sau deschideți panoul Control versiuni (vezi [Ramurile](#ramurile)). Înainte de a permite git, sau în
afara unui depozit, un clic deschide panoul Control versiuni. Țineți mouse-ul deasupra pentru
detalii.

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

Când deschideți un proiect aflat într-un depozit git, panoul este adăugat în stânga, lângă
Explorator, fără să ia focalizarea. Este adăugat o singură dată pentru fiecare proiect: dacă îl
închideți, rămâne închis până deschideți alt proiect. Un proiect care nu este într-un depozit nu îl
primește, decât dacă l-ați deschis dumneavoastră. Îl puteți deschide oricând cu **Vizualizare →
Control versiuni**, **Git → Control versiuni**, din paleta de comenzi (*Afișează Controlul
versiunilor*) sau cu un clic pe ramura din bara de stare. Arată:

- ramura, ↑înainte ↓în urmă și dosarul depozitului, cu **Sincronizează** și un meniu **⋯** (Commit…,
  Preia (fetch), Aduce (pull), Trimite (push), Publică ramura, Pune deoparte munca…, Munca pusă
  deoparte…, Anulează ultimul commit…, Modifică ultimul commit…, Revert pentru un commit…, Etichetă
  nouă…, Etichete…, Adaugă un depozit la distanță…, Deschide dosarul depozitului);
- ce rulează („Se preia (fetch)…”), cu progresul lui git și **Renunță**;
- un rând despre ultima operație (*Sincronizat.*, *Autentificare anulată.*);
- cât timp o îmbinare este oprită pe conflicte, grupul **Conflicte**: fiecare fișier în conflict cu
  acțiunile lui, apoi **Încheie îmbinarea** și **Renunță la îmbinare** (vedeți
  [Conflictele](#conflictele));
- o notă când un rebase sau un cherry-pick pornit în altă parte este încă în desfășurare (încheiați-l
  sau anulați-l într-un terminal);
- fișierele modificate, în cel mult două grupuri:
  - **Modificări în proiect**: fișiere din dosarul deschis;
  - **Alte modificări în acest depozit**: când depozitul cuprinde mai mult decât proiectul (de
    exemplu un depozit pentru o întreagă zonă carstică), modificările din afara dosarului deschis
    sunt listate aici.

Fiecare rând are **Deschide**, **Compară cu ultimul commit** și, pentru un fișier pe care ultimul
commit îl are, **Renunță la modificări**. Un dublu clic pe rând îl compară (sau îl deschide, pentru
un fișier nou). Un clic dreapta pe rând oferă **Adaugă la .gitignore** (vedeți
[Fișiere pe care git nu trebuie să le păstreze](#fișiere-pe-care-git-nu-trebuie-să-le-păstreze)).
Butonul de reîmprospătare de sus citește din nou starea.

Când dosarul deschis nu se află într-un depozit, panoul oferă **Pune proiectul în git…** și
**Clonează…**.

## Sincronizarea

**Sincronizează** (în panou sau **Git → Sincronizează**) face tot drumul, în pași ficși:

1. **Salvare.** Editoarele cu modificări nesalvate sunt listate; alegerea este Salvează sau Renunță,
   pentru că ce rămâne nesalvat ar lipsi din commit.
2. **Commit.** Dacă s-a schimbat ceva în dosarul deschis, se deschide foaia de commit (mai jos).
3. **Preluare (fetch)** a ce au trimis ceilalți și, dacă există ceva, **îmbinare** în ramura
   dumneavoastră.
4. **Trimitere (push)** a commiturilor dumneavoastră. Dacă între timp a trimis altcineva, ThIDE mai
   preia și îmbină o dată, apoi trimite din nou.

Munca dumneavoastră intră în commit înainte ca git să atingă vreun fișier, așa că, orice s-ar
întâmpla apoi, versiunea dumneavoastră rămâne în istoric.

Sincronizează este dezactivat, iar indicația lui spune de ce, cât timp nu există o ramură din amonte
(folosiți **Publică ramura**), nu există încă niciun commit, HEAD este detașat sau o îmbinare nu este
încheiată (rezolvați-o și încheiați-o sau renunțați la ea: vedeți [Conflictele](#conflictele)).

### Foaia de commit

Fișierele modificate din dosarul deschis, toate bifate. Debifați un fișier ca să-l lăsați în afara
acestui commit.

Mesajul este propus după ce schimbă fișierele bifate în datele topografice: „Adaugă topografia
Galeria de jos (12 vize, 64,3 m), echipa Ana Pop, Dan Vasile, 2026-02-14”, „Extinde topografia
intrare (+3 vize, +18,2 m)” sau „Actualizează 3 topografii”, cu câte un rând pentru fiecare
topografie dedesubt (vize adăugate, șterse sau corectate, radieri, stații mutate, puncte fixe,
echivalări). Când fișierele bifate nu schimbă date topografice (doar desene, note sau setări),
mesajul numește fișierele („Actualizează intrare.th; adaugă nord.th”). Rândul de sub mesaj spune
care dintre ele este. Propunerea urmează bifele până scrieți ceva în mesaj; de atunci rămâne al
dumneavoastră. Mesajele sunt scrise implicit în limba interfeței; dacă toți membrii clubului citesc
depozitul într-o anumită limbă, alegeți engleza sau româna în **Setări → Git**.

Fișierele de peste 50 MB sunt marcate (dimensiunea se
schimbă în **Setări → Git**): serviciile de găzduire avertizează la 50 MB și refuză fișierele de peste
100 MB, așa că gândiți-vă de două ori înainte să puneți în commit o scanare mare. Când depozitul
folosește Git LFS, avertismentul vă amintește să verificați că aceste fișiere se potrivesc cu o regulă
LFS din `.gitattributes`. Configurarea LFS rămâne în grija dumneavoastră (`git lfs track`); ThIDE nu o
face.

Când depozitul cuprinde mai mult decât proiectul, este oferit doar dosarul deschis; modificările din
altă parte rămân cum sunt.

### Verificarea dinainte de commit

Foaia verifică fișierele pe care urmează să le puneți în commit, ca panoul Diagnostice (sintaxă,
referințe între fișiere, bucle, erori grosolane, stații folosite dar nemăsurate …), și listează
erorile și avertismentele găsite în fișierele bifate, cu fișierul și rândul. Debifarea unui fișier
îi scoate constatările din listă. **Mergi la**, lângă o constatare, închide foaia și deschide
fișierul ei la acel rând în editor, ca să-l puteți corecta; un mesaj pe care l-ați scris se păstrează,
iar următoarea foaie de commit începe cu el. Erorile din fișiere care nu fac parte din acest commit sunt doar
numărate. Verificarea avertizează și despre fișierele pe care le folosește proiectul (prin `source`,
`input` sau `load`, de la thconfig-ul activ) și pe care git tot nu le-ar avea după acest commit: un
fișier nou pe care nu l-ați bifat sau unul lăsat deoparte de `.gitignore`. Colegilor care aduc
modificările le-ar lipsi. **Mergi la** deschide rândul care îl include. Când sunt erori, butonul devine **Commit oricum**: o topografie stricată poate fi pusă
totuși în commit, dar o vedeți înainte. Când **Rulează și o compilare Therion** este activ în
**Setări → Git**, Therion compilează și proiectul, într-un dosar separat (nu se scrie nimic în
proiect), iar erorile lui se adaugă; durează mai mult, de aceea este dezactivat implicit.

### Când îmbinarea nu poate continua

- **Fișiere în cale.** Modificările care sosesc ating un fișier pe care l-ați modificat, dar fără
  commit (unul debifat, de exemplu). Git nu îl suprascrie, așa că nu se îmbină nimic. ThIDE numește
  fișierele și propune să facă commit cu ele și să continue sau să **pună deoparte munca** și să
  continue: modificările fără commit sunt puse deoparte, îmbinarea rulează, iar apoi ThIDE propune să
  le readucă (vedeți [Punerea deoparte a muncii](#punerea-deoparte-a-muncii)).
- **Conflicte.** Și dumneavoastră, și altcineva ați modificat aceleași rânduri dintr-un fișier.
  Munca dumneavoastră are commit și este în siguranță. ThIDE listează fișierele și oferă **Rezolvă**
  sau **Renunță la îmbinare**, care revine la ultimul dumneavoastră commit. **Rezolvă** deschide
  vizualizarea Conflicte de îmbinare: vedeți [Conflictele](#conflictele).

După o îmbinare, fișierele schimbate de git sunt reîncărcate în editoare, iar proiectul este indexat
din nou.

### Când s-a schimbat automatizarea proiectului

Dacă o aducere (pull) schimbă hook-urile, sarcinile sau macro-urile din `.thide` ale proiectului (ele
rulează comenzi pe calculatorul dumneavoastră), un dosar de încredere încetează să mai fie de
încredere. ThIDE arată modificările și întreabă dacă îi acordați din nou încrederea; până atunci nu
rulează nimic definit de proiect.

### Hook-uri după o sincronizare

Un hook pentru evenimentul *SyncFinished* (vedeți [Hook-uri de script](20-extensibility.md#hook-uri-de-script))
rulează când o **Sincronizare**, o **Aducere** (pull) sau o **Trimitere** (push) s-a încheiat — după ce
i s-a răspuns la întrebări, fie că a reușit, fie că nu. Află ce operație a fost, dacă a reușit, cum s-a
încheiat și commitul de dinainte și cel de după (`THIDE_GIT_FROM`, `THIDE_GIT_TO`; `${gitFrom}`,
`${gitTo}`), ca să poată, de exemplu, recompila numai când au venit commituri noi. Preluarea (fetch),
Commit-ul și ceilalți pași nu rulează niciunul. Hook-urile *SyncFinished* ale proiectului rulează numai
într-un dosar de încredere, ca orice alt hook al proiectului; iar când chiar aducerea le-a schimbat și
nu ați acordat din nou încrederea dosarului, ele sunt lăsate deoparte fără o a doua întrebare.

## Conflictele

Un conflict înseamnă că dumneavoastră și altcineva ați modificat aceleași rânduri dintr-un fișier,
iar git nu poate ști care versiune este cea bună. Oameni diferiți care lucrează la fișiere de
topografie diferite se întâlnesc rar; conflictele vin din fișierele index comune (listele de rânduri
`input`) și de la doi oameni care redesenează același scrap `.th2`. Sincronizați des și preluați la
deschiderea proiectului (activat implicit), și veți vedea „↓ în urmă” înainte să începeți să editați.

Sincronizarea face commit cu munca dumneavoastră înainte de îmbinare, așa că nimic din ce alegeți aici
nu o poate pierde: versiunea dumneavoastră rămâne în istoric orice ați păstra.

### Vizualizarea Conflicte de îmbinare

Se deschide singură când o sincronizare se oprește pe conflicte și alegeți **Rezolvă**, și când
deschideți un proiect aflat încă în mijlocul unei îmbinări (dintr-o sesiune anterioară sau pornită
într-un terminal). O puteți deschide și cu **Git → Conflicte de îmbinare** sau din grupul
**Conflicte** al panoului Control versiuni, care oferă aceleași acțiuni.

Fiecare fișier în conflict apare cu ce a făcut fiecare parte (*Modificat de ambele părți*, *Șters de
ceilalți*, *Șters de dumneavoastră* …) și câte blocuri de conflict au mai rămas în el. Pentru fiecare
fișier:

- **Păstrează-l pe al meu**: versiunea dumneavoastră a întregului fișier, ca în ultimul commit.
- **Ia-l pe al lor**: versiunea primită a întregului fișier.
- **Deschide și editează**: deschideți fișierul și combinați de mână cele două versiuni (mai jos).
- **Combină adăugările** (fișiere topografice și de configurare): păstrează ce au adăugat ambele părți, când asta este
  tot ce au făcut (mai jos).
- **Compară**: versiunea dumneavoastră, strămoșul comun și versiunea lor, una lângă alta, cu
  rândurile schimbate de fiecare parte evidențiate. Doar pentru citire.
- **Marchează ca rezolvat**: fișierul este acum cum trebuie. Un editor deschis este salvat mai întâi.
  Cât timp fișierul mai are marcaje de conflict, ThIDE întreabă înainte să-l marcheze, pentru că
  marcajele ar intra în commit.

Păstrează-l pe al meu și Ia-l pe al lor înlocuiesc fișierul pe disc. Dacă editorul lui are
modificări nesalvate, ThIDE întreabă mai întâi. În ambele cazuri fișierul este marcat ca rezolvat.

Când una dintre părți a șters fișierul, alegerea este spusă clar: *Păstrează fișierul* sau *Acceptă
ștergerea* când l-au șters ceilalți, *Acceptă ștergerea* sau *Readu fișierul* când l-ați șters
dumneavoastră.

Un fișier binar, precum o scanare sau o fotografie, nu poate fi combinat rând cu rând: oferă doar
Păstrează-l pe al meu și Ia-l pe al lor.

### Fișiere topografice în care ambele părți doar au adăugat

Cele mai multe conflicte din fișierele topografice vin de la doi speologi care adaugă în același loc:
fiecare a adăugat un rând `input` în fișierul index sau vize la sfârșitul aceluiași centreline. Nimic
nu este de fapt în conflict, ambele adăugări trebuie să rămână. **Combină adăugările** face asta
pentru un fișier `.th` și pentru un `.thconfig` (sau un fișier numit `thconfig`):

- rândurile `input` și, într-un thconfig, rândurile `source`: ale dumneavoastră, apoi ale lor,
  niciunul de două ori (un `source` singur, care deschide un bloc în linie, nu se combină);
- rândurile de vize adăugate la același centreline: ale dumneavoastră, apoi ale lor; un rând adăugat
  de ambele părți este păstrat o singură dată;
- rândurile `equate`: ale dumneavoastră, apoi ale lor, niciunul de două ori.

Compară fiecare bloc cu strămoșul comun și combină doar când ambele părți **doar au adăugat** rânduri
acolo. Un rând modificat sau șters, rânduri de vize lângă alte comenzi (un rând `data` nou, un rând
`flags`), rânduri adăugate sub rânduri `data` diferite sau date în stilul `newline` lasă fișierul cum
este, iar un mesaj spune de ce și la ce rând. Fișierul combinat este verificat înainte de a fi scris:
dacă ar avea o eroare sau un avertisment pe care nu le avea niciuna dintre părți, rămâne în conflict.
Când toate blocurile se combină, fișierul este marcat ca rezolvat.

Același lucru rulează singur după ce îmbinarea unei sincronizări se oprește pe conflicte (**Setări →
Git → După ce o îmbinare se oprește pe conflicte, combină fișierele topografice în care ambele părți
doar au adăugat rânduri**, activ implicit). O notificare numește fișierele combinate. Când nu mai
rămâne niciun conflict, sincronizarea încheie îmbinarea și trimite ca și cum nu ar fi fost niciunul;
altfel vizualizarea Conflicte de îmbinare arată ce v-a rămas de rezolvat.

Când nu mai rămâne niciun fișier în conflict, **Încheie îmbinarea** face commit pentru îmbinare. Apoi
**Sincronizează** o trimite la depozitul la distanță. **Renunță la îmbinare** revine oricând la
ultimul dumneavoastră commit, ca și cum sincronizarea nu ar fi îmbinat nimic.

### Blocurile de conflict din editor

Git scrie ambele versiuni într-un fișier text aflat în conflict, între rânduri de marcaj:

```
<<<<<<< HEAD
    1 2 5.50 90 0
=======
    1 2 5.70 90 0
>>>>>>> origin/main
```

Rândurile de după `<<<<<<<` sunt ale dumneavoastră, cele de după `=======` sunt ale lor. Cu stilul de
conflict `diff3` al lui git există și o a treia parte, după `|||||||`: strămoșul comun.

În editor fiecare bloc este colorat (ale dumneavoastră verde, ale lor albastru, strămoșul portocaliu,
rândurile de marcaj gri), iar rândul `<<<<<<<` poartă patru acțiuni:

- **Păstrează-l pe al meu** și **Ia-l pe al lor**: doar acest bloc;
- **Păstrează-le pe amândouă**: rândurile dumneavoastră, apoi ale lor (de exemplu pentru două rânduri
  `input` care trebuie să rămână amândouă);
- **Combină adăugările** (fișiere topografice și de configurare): doar acest bloc, cum este descris mai sus, astfel
  încât un rând adăugat de ambele părți să nu fie scris de două ori;
- **Compară**: cele trei versiuni ale întregului fișier, una lângă alta.

Fiecare este un singur pas pentru **Editare → Anulează**. Puteți edita blocul și de mână: ștergeți
rândurile de marcaj și păstrați ce este corect. Apoi salvați și **Marchează ca rezolvat**.

### Marcaje rămase

Un fișier Therion cu un rând de marcaj (unul care începe chiar la începutul rândului cu `<<<<<<<`,
`|||||||`, `=======` sau `>>>>>>>`) primește o eroare în panoul Diagnostice: *Conflict de îmbinare
nerezolvat*. **Compilarea** refuză să pornească cât timp un fișier al proiectului are unul și numește
fișierul și rândul, în loc să lase Therion să se oprească cu un mesaj care nu spune ce este greșit.

## Punerea deoparte a muncii

**Git → Pune deoparte munca…** (și în meniul ⋯ al panoului) pune deoparte toate modificările fără
commit din depozit, inclusiv fișierele noi, și readuce fișierele cum sunt în ultimul commit. Dați-i un
nume pe care îl veți recunoaște; se propune unul cu data. Editoarele cu modificări nesalvate sunt
salvate mai întâi, ca să fie puse și ele deoparte. Nimic nu părăsește calculatorul. (Git numește asta
*stash*.)

**Git → Munca pusă deoparte…** arată ce este deoparte, cea mai nouă prima:

- **Readu** pune modificările înapoi în fișiere și le scoate din listă;
- **Readu o copie** face la fel, dar le păstrează în listă;
- **Șterge** le aruncă, după ce întreabă.

Dacă unele fișiere s-au schimbat de când munca a fost pusă deoparte, pe aceleași rânduri, readucerea
le lasă în conflict. Se deschide vizualizarea Conflicte de îmbinare: *a mea* este versiunea actuală,
*a lor* cea pusă deoparte. Rezolvați acolo fiecare fișier; după aceea nu mai este nimic de încheiat.
Munca rămâne și în listă până o ștergeți.

## Anularea sau modificarea ultimului commit

**Anulează ultimul commit…** retrage ultimul commit și păstrează modificările lui în fișiere, gata
pentru un nou commit. **Modifică ultimul commit…** deschide foaia de commit cu mesajul ultimului
commit: schimbați mesajul, bifați fișierele modificate pe care vreți să le adăugați și alegeți
**Modifică**.

Amândouă sunt oferite doar cât timp commitul este doar al dumneavoastră: ThIDE refuză de îndată ce
o ramură la distanță are commitul (a fost trimis, deci colegii îl pot avea), pentru un commit de
îmbinare, pentru primul commit al depozitului (doar anularea) și când HEAD este detașat. Schimbarea
unui commit trimis ar rescrie istoricul pe care îl au deja alții; faceți în schimb un nou commit sau
un revert.

## Revert pentru un commit

**Git → Revert pentru un commit…** deschide [Istoricul](#istoricul); selectați commitul și apăsați
**Revert**. ThIDE face un commit nou care anulează modificările acelui commit. Istoricul se
păstrează, deci acesta este modul sigur de a retrage ceva deja trimis. Commiturile de îmbinare nu se
pot anula astfel.

Dacă unele fișiere au modificări fără commit, ThIDE propune să le pună mai întâi deoparte și să le
readucă după revert. Dacă commituri ulterioare au modificat aceleași rânduri, revertul se oprește la
conflicte: rezolvați-le în vizualizarea Conflicte de îmbinare ca la o îmbinare, apoi **Încheie
revertul** sau **Renunță la revert** pentru a lăsa totul cum era. Dacă, după rezolvare, nu mai rămâne
nimic de schimbat, revertul se încheie fără commit.

## Etichetele

O etichetă (tag) numește definitiv un moment din istoricul proiectului: o campanie de cartare,
versiunea tipărită a unei hărți. **Git → Etichetă nouă…** etichetează ultimul commit cu un nume și o
descriere (etichetă adnotată). **Git → Etichete…** arată etichetele, cele mai noi primele, cu:

- **Nouă…**;
- **Deschide doar pentru citire**: deschide proiectul cum era la acea etichetă, într-o copie doar
  pentru citire (mai jos);
- **Compilează cum era**: compilează proiectul cum era la acea etichetă și îl compară cu cel de azi
  (vedeți [Proiectul așa cum era](#proiectul-așa-cum-era));
- **Trimite** trimite eticheta aleasă în depozitul la distanță, iar **Trimite toate** le trimite pe
  toate; amândouă merg la depozitul la distanță al ramurii din amonte, după aceleași verificări ca o
  trimitere (vedeți [Coordonatele dintr-o trimitere](#coordonatele-dintr-o-trimitere));
- **Șterge** șterge eticheta de pe acest calculator, după ce întreabă. O copie deja trimisă rămâne în
  depozitul la distanță; ThIDE nu șterge etichete acolo.

**Deschide doar pentru citire** scrie fișierele cum erau la etichetă într-un dosar al ThIDE din
dosarul temporar, le marchează doar pentru citire și îl deschide în locul proiectului. O notificare
oferă **Înapoi la proiectul meu**. Copia nu are istoric git și nu este o copie de lucru: modificările
făcute acolo nu se păstrează. Este ștearsă când o părăsiți (sau, dacă ThIDE a fost închis înainte, la
o pornire ulterioară).

## Munca în fișiere: o expediție fără rețea

În tabără de multe ori nu există rețea și nici server, dar există mai multe laptopuri. Git poate duce
totuși munca de la unul la altul într-un fișier (un *git bundle*), pe un stick USB sau trimis pe orice
altă cale. Nu este nevoie de un depozit la distanță pe niciuna dintre părți.

**Git → Exportă munca nouă într-un fișier…** scrie commiturile ramurii curente pe care celălalt laptop
nu le are. Întreabă ce are deja acel laptop:

- **Tot până la ultimul fișier schimbat**: alegerea obișnuită după ce laptopurile au schimbat un
  fișier; ThIDE ține minte, pentru fiecare ramură, până unde au ajuns ultimul fișier trimis și ultimul
  fișier primit (și uită asta când ramura este ștearsă);
- **Ce are deja depozitul la distanță**: când ambele laptopuri s-au sincronizat ultima dată cu același
  server înainte de plecare;
- **Tot până la o etichetă sau un commit**, de exemplu eticheta pusă înaintea expediției;
- **Nimic încă: scrie tot istoricul**: merge întotdeauna și face un fișier mai mare.

Apoi propune un nume de fișier format din proiect, ramură, dată și oră și spune câte commituri a scris.
Când celălalt laptop are deja tot, nu scrie nimic și spune asta.

**Git → Importă munca dintr-un fișier…** pe celălalt laptop verifică întâi fișierul cu git, apoi
aduce commiturile lui și le îmbină exact ca [Sincronizarea](#sincronizarea): același drum pentru
conflicte, aceeași reîncărcare a fișierelor deschise și a indexului și aceeași întrebare când s-a
schimbat automatizarea proiectului. Nu se trimite nimic. Dacă fișierul pornește de la commituri pe
care acest laptop nu le are (a fost exportat de la un punct prea înaintat), nu se schimbă nimic, iar
mesajul arată commiturile care lipsesc: exportați din nou de la un punct mai vechi sau cu tot
istoricul. Un fișier care nu a fost copiat complet este refuzat la fel.

Ambele comenzi sunt și în meniul ⋯ al panoului Control versiuni și în paleta de comenzi. Acasă, o
**Sincronizare** obișnuită cu serverul duce totul mai departe.

## Fișiere primite păstrate cum au sosit

Când importați un fișier TopoDroid, Survex, Compass sau GPX aflat în proiect (din dosarul de intrare
sau cu o comandă de import), ThIDE face întâi un commit doar pentru fișierul primit, neschimbat, cu un
mesaj ca „Import brut: ziua3.th (TopoDroid)”, apoi face modificările importului, care rămân pentru
commitul dumneavoastră. Astfel datele originale rămân în istoric chiar după ce fișierele topografice
sunt editate. Nu se face, cu o notificare, când alte modificări sunt deja adăugate în index
(`git add`), când `.gitignore` lasă fișierul deoparte sau cât timp o îmbinare nu este terminată;
importul continuă în toate cazurile. Opțiunea este activă implicit și aparține proiectului
(**Setări → Git**).

git poate păstra doar fișiere aflate în depozitul proiectului. Implicit, un fișier importat din altă
parte a discului rămâne unde este și nu primește commit. Dacă activați **Acest proiect: copiază întâi
în dosarul de intrare un fișier importat din afara proiectului** (**Setări → Git**, salvat în
`.thide/project.json` al proiectului), ThIDE pune o copie în dosarul de intrare și face commit pentru
acea copie așa cum a sosit. Un fișier cu același nume și același conținut este refolosit; unul diferit
este păstrat, iar copia primește un nume ca `ziua3-2.th`.

## Hărți compilate pe server

Cele mai multe servicii de găzduire git pot rula o lucrare la fiecare trimitere (CI). **Setări → Git →
Compilează hărțile pe server la fiecare trimitere** (dezactivat implicit) scrie un fișier de flux de
lucru care instalează Therion, compilează fiecare thconfig al proiectului și păstrează hărțile și
modelele exportate ca rezultate pe care le puteți descărca din pagina serviciului pentru acea rulare:

1. Activați opțiunea și alegeți **Găzduirea**: Forgejo (`.forgejo/workflows/thide-maps.yml`), Gitea
   (`.gitea/workflows/thide-maps.yml`), GitHub (`.github/workflows/thide-maps.yml`) sau GitLab
   (`.gitlab-ci.yml`).
2. Alegeți de unde vine Therion: pachetul Debian/Ubuntu `therion` (implicit) sau o imagine de
   container care are deja Therion; pentru Forgejo, Gitea și GitHub imaginea trebuie să aibă și
   Node.js, pe o bază Debian sau Ubuntu, pentru pasul de checkout.
3. **Previzualizează și scrie…** arată fișierul înainte să fie scris ceva. ThIDE nu suprascrie
   niciodată un fișier pe care nu l-a scris el: dacă `.gitlab-ci.yml` există deja, de exemplu,
   adăugați compilarea de mână în el.
4. Faceți commit și trimiteți fișierul ca pe orice altă modificare. Compilarea pornește pe server odată
   cu acea trimitere.

Pe Forgejo și Gitea, Actions trebuie să fie activat pentru depozit și trebuie să existe un runner;
eticheta runnerului (`runs-on`) poate trebui schimbată pentru serverul dumneavoastră. Dezactivarea
opțiunii oferă ștergerea fișierelor scrise de ThIDE; faceți commit pentru ștergere ca să opriți
compilarea pe server.

## Fișiere pe care git nu trebuie să le păstreze

Faceți clic dreapta pe un fișier sau dosar în Explorator, sau pe un rând din panoul Control
versiuni, și alegeți **Adaugă la .gitignore**:

- **Acest fișier** sau **Acest dosar**;
- **Toate fișierele \*.ext**: toate fișierele cu aceeași extensie, oriunde.

Rândul intră în `.gitignore` din dosarul proiectului (sau din depozit, pentru fișiere din afara
proiectului). Dacă git urmărește deja fișiere care se potrivesc, `.gitignore` singur nu schimbă asta:
ThIDE le listează și propune să nu le mai urmărească (`git rm --cached`). Rămân pe calculatorul
dumneavoastră, dar următorul commit le scoate din depozit, iar copiile colegilor se șterg la
următoarea lor sincronizare. Păstrați o copie în altă parte dacă au nevoie de fișiere.

## Commit, preluare, aducere și trimitere separat

Meniul **⋯** și meniul **Git** au și pașii separați:

- **Commit…**: salvare, apoi foaia de commit; nimic nu pleacă de pe calculator.
- **Preia (fetch)**: vedeți ce au trimis ceilalți (↓ în bara de stare) fără să vi se schimbe
  fișierele.
- **Aduce (pull)**: preluare și îmbinare. Modificările fără commit nu intră întâi în commit; o
  îmbinare care le-ar suprascrie se oprește și le numește.
- **Trimite (push)**: trimite commiturile. Dacă depozitul la distanță are commituri pe care nu le
  aveți încă, o spune: faceți întâi Aduce (pull) sau Sincronizează.
- **Publică ramura**: trimite o ramură care nu are încă amonte și face din ramura de la distanță
  amontele ei.

## Autentificarea

ThIDE nu stochează parole, tokenuri sau fraze de acces. Le rețin asistenții de credențiale ai lui
git: Git Credential Manager (parte din Git for Windows, oferă autentificare în browser pentru GitHub,
GitLab și Bitbucket), keychain-ul macOS sau libsecret pe Linux. Cheile SSH și agentul SSH
funcționează ca într-un terminal.

Când un server cere un nume de utilizator și o parolă (sau un token de acces), ThIDE arată o singură
fereastră **Autentificare pe serverul git**, cu ambele câmpuri. Într-o operație se cere o singură
dată: o **sincronizare** rulează o preluare și o trimitere (iar dacă trimiterea a fost depășită, încă
o preluare și o trimitere), fiecare fiind o comandă git separată, și toate folosesc ce ați scris.
Fără un asistent de credențiale, git uită autentificarea imediat ce se termină fiecare comandă, așa
că înainte fiecare sincronizare întreba de două ori, de fiecare dată întâi numele și apoi parola.
Dacă autentificarea este refuzată, următoarea operație întreabă din nou.

Pe Windows, cu Git Credential Manager instalat (implicit în Git for Windows), o autentificare HTTPS
arată fereastra proprie a lui Git Credential Manager în locul celei din ThIDE, adesea o autentificare
în browser. Este normal: Git Credential Manager reține apoi autentificarea, iar operațiile următoare
nu mai întreabă.

Între operații, o autentificare este păstrată doar de un asistent de credențiale:

- Când git are unul, fereastra de autentificare îl numește și spune unde păstrează autentificările.
- Când git nu are niciunul, fereastra oferă **Păstrați-o cu** asistentul sigur pe care îl are acest
  calculator (Git Credential Manager, Managerul de acreditări Windows, keychain-ul macOS, libsecret
  sau, altfel, memoria git timp de 48 de ore de la ultima folosire, care nu scrie nimic pe disc),
  pentru toate proiectele sau doar pentru acest proiect. Nu se schimbă nimic dacă nu bifați: atunci ThIDE setează `credential.helper` în configurația git și îi
  dă autentificarea acelui asistent după ce a reușit. Asistentul `store`, care scrie în text simplu,
  nu este oferit niciodată. Pe un calculator folosit de mai multe persoane cu același cont (laptopul
  clubului sau al taberei), nu bifați cu memoria git: timp de 48 de ore oricine de la acel calculator
  ar putea trimite în numele dumneavoastră.

Butonul **?** din fereastra de autentificare și din **Setări → Git → Autentificare** spune ce
asistenți folosește git, unde păstrează fiecare autentificările (de exemplu Panou de control →
Manager de acreditări → Acreditări Windows, Keychain Access, Parole și chei), cum se șterge una și
unde sunt cheile SSH (`~/.ssh`).

Când git sau ssh au nevoie să întrebe altceva (fraza de acces a unei chei sau „cheie de gazdă
necunoscută, continuați?”), ThIDE arată întrebarea cuvânt cu cuvânt, cu același ajutor **?**. O
parolă este mascată (bifați *Arată ce scriu* ca să o vedeți). Renunță oprește curat operația, cu
*Autentificare anulată*. Pentru o cheie de gazdă necunoscută, comparați amprenta cu cea publicată de
club sau de serviciul de găzduire înainte să răspundeți **Da**. Și fraza de acces a unei chei se cere
o singură dată pe operație; ca să o scrieți o singură dată pe sesiune, adăugați cheia în agentul SSH
(`ssh-add`).

Micul program care duce aceste întrebări de la git la ThIDE, `thide-askpass`, este instalat lângă
ThIDE.

## Clonarea unui proiect

**Fișier → Clonează un depozit…**, **Git → Clonează…** sau *Clonează un depozit…* pe pagina de bun
venit:

1. Dați adresa (`https://…`, `git@gazda:club/pestera.git`) sau alegeți un dosar (**Dosar…**), de
   exemplu un stick USB sau o unitate partajată.
2. Alegeți unde să fie pus și numele dosarului.
3. **Clonează**. ThIDE deschide dosarul nou. Git are voie acolo; automatizarea `.thide` a proiectului
   cere în continuare încredere, ca pentru orice dosar.

Adresele `http://` simple primesc un avertisment: parolele circulă necriptate. Adresele care ar face
git să ruleze o comandă (`ext::…`) sunt refuzate.

## Punerea unui proiect în git

**Git → Pune proiectul în git…** (sau butonul din panoul Control versiuni) transformă dosarul
deschis într-un depozit:

1. ThIDE arată fișierele `.gitignore` și `.gitattributes` pe care le va scrie. Le puteți modifica;
   nu se scrie nimic înainte să confirmați.
   - `.gitignore` listează ce exportă de fapt thconfig-urile proiectului (`export … -o …`), plus
     `therion.log` și configurările temporare ThIDE. Nu este o listă de extensii, pentru că un
     `.pdf` sau un `.png` poate fi rezultat într-un proiect și scanare în altul.
   - `.gitattributes` păstrează sfârșiturile de linie la fel pe orice calculator pentru fișierele
     text Therion și marchează scanările și hărțile ca binare. Stocarea fișierelor mari (LFS) nu se
     configurează.
2. `git init`, cele două fișiere, apoi foaia de commit pentru primul commit.
3. ThIDE propune **Adaugă un depozit la distanță…**.

## Adăugarea unui depozit la distanță și publicarea

**Git → Adaugă un depozit la distanță…** cere un nume (implicit `origin`) și o adresă: un serviciu de
găzduire, un server al clubului sau un dosar, de exemplu un depozit „bare” pe un stick USB. ThIDE
propune apoi să publice acolo ramura curentă.

### Este public depozitul la distanță?

Locațiile peșterilor sunt sensibile, iar un depozit public publică coordonatele intrărilor. Înainte
de prima trimitere către un depozit la distanță, ThIDE verifică dacă oricine îl poate citi fără
autentificare. Pentru o adresă SSH la GitHub, GitLab, Bitbucket, Codeberg sau Gitea, verifică adresa
https a aceluiași depozit. Dacă depozitul poate fi citit, ThIDE vă avertizează o dată pentru acel
depozit și întreabă dacă trimiteți totuși. Verificarea este orientativă: un depozit despre care nu
poate afla nimic este verificat din nou data viitoare. O puteți opri, sau puteți cere verificarea
tuturor din nou, în **Setări → Git**.

### Coordonatele dintr-o trimitere

Înainte de fiecare trimitere către un depozit la distanță pe care îl poate citi oricine, ThIDE se
uită la ce ar publica trimiterea acolo pentru prima dată: puncte fixe într-un sistem de coordonate
real (un `fix` cu orice `cs` în afară de local) și intrările a căror poziție o dau acestea. Dacă
există, le listează și întreabă: **Trimite oricum** sau **Anulează**. Intrările pe care nu le
localizează niciun punct fix apar doar la *Intrări fără coordonate*, pentru că nu dau nicio poziție.
Coordonatele pe care depozitul le are deja nu mai sunt listate.

Bifați **Nu trimite niciodată coordonatele acestui proiect într-un depozit la distanță public** ca
să devină regula proiectului. Regula se păstrează în `.thide/project.json` al proiectului, deci
călătorește cu proiectul și o respectă tot clubul: de atunci o asemenea trimitere se oprește, cu o
notă care spune de ce. Regula se pornește sau se oprește în **Setări → Git** (*Acest proiect: nu
trimite niciodată coordonate într-un depozit la distanță public*). Regula este verificată chiar și
când verificarea depozitelor publice este oprită.

Trimiterea etichetelor este verificată la fel: o etichetă pe un commit pe care depozitul la distanță
nu îl are încă poate publica și ea coordonate. O etichetă pe un commit pe care depozitul îl are deja
nu adaugă nimic și nu este listată.

Când proiectul are regula pornită și ThIDE **nu a putut afla dacă depozitul la distanță este public
sau privat** (serverul poate cere autentificare înainte să răspundă sau nu a putut fi contactat),
listează totuși ce ar publica trimiterea și spune clar că nu a putut afla. Trimiteți doar dacă știți
că depozitul este privat (**Trimite, este privat**); bifați *Acest depozit la distanță este privat:
nu mai întreba pentru el* ca să nu mai fiți întrebat (**Verifică-le pe toate din nou** din **Setări →
Git** uită acest lucru). Fără regulă, un asemenea depozit primește trimiterea ca înainte.

## Setări → Git

- **Programul git**: calea completă a git, dacă ThIDE nu îl găsește (aceeași setare ca în Unelte
  externe).
- **Numele și emailul pentru commituri**, salvate în configurația git globală. Când lipsesc, ThIDE le
  cere înainte de primul commit, cu o căsuță *Doar pentru acest proiect*.
- **Preia (fetch) la deschiderea unui proiect** (activ implicit): arată „↓ în urmă” înainte să
  începeți editarea, ceea ce evită cele mai multe conflicte. Nu cere niciodată autentificare; dacă
  este nevoie de ea, panoul o spune.
- **Verifică în fundal commiturile colegilor** (dezactivat implicit), la fiecare câteva minute.
  Preia discret, ca preluarea la deschidere: nu cere niciodată autentificare (bara de stare spune când
  este nevoie de ea) și nu schimbă niciun fișier. Când au sosit commituri noi, o notificare spune
  câte, cu un buton **Sincronizează**. Fiecare tranșă este anunțată o singură dată.
- **Verifică dacă oricine poate citi un depozit la distanță** înainte de prima trimitere (activ
  implicit).
- **Avertizează pentru fișiere de peste** N MB în foaia de commit (implicit 50 MB).
- **Limba mesajelor de commit propuse**: La fel ca interfața (implicit), engleză sau română.
- **Rulează și o compilare Therion la verificarea dinainte de commit** (dezactivat implicit).
- **O stație se consideră mutată peste** N m (implicit 0,05 m), pentru raportul *Ce s-a schimbat*.
  Pozițiile se calculează fără închiderea buclelor, deci o valoare foarte mică poate lista stații din
  bucle care nu s-au mutat de fapt.
- **După ce o îmbinare se oprește pe conflicte, combină fișierele topografice în care ambele părți doar
  au adăugat rânduri** (activ implicit): vedeți
  [Fișiere topografice în care ambele părți doar au adăugat](#fișiere-topografice-în-care-ambele-părți-doar-au-adăugat).
- **Desenează și vizele scoase (întrerupt) la evidențierea galeriilor noi** (activ implicit): vedeți
  [Galeriile noi în Vizualizatorul 3D și în Previzualizare drumuire](#galeriile-noi-în-vizualizatorul-3d-și-în-previzualizare-drumuire).
- **Acest proiect: face commit pentru fișierele topografice primite așa cum au sosit, înainte de
  import** (activ implicit): vedeți
  [Fișiere primite păstrate cum au sosit](#fișiere-primite-păstrate-cum-au-sosit); se scrie în
  `.thide/project.json` al proiectului.
- **Hărți compilate pe server** (dezactivat implicit): vedeți
  [Hărți compilate pe server](#hărți-compilate-pe-server).
- **Acest proiect: nu trimite niciodată coordonate într-un depozit la distanță public**: regula
  proiectului (vezi [Coordonatele dintr-o trimitere](#coordonatele-dintr-o-trimitere)); se scrie în
  `.thide/project.json` al proiectului.
- **Autentificare**: asistenții de credențiale pe care îi folosește git și unde păstrează fiecare
  autentificările (**?** explică cum se șterge una). Când nu este niciunul, **Configurează** setează
  asistentul sigur pe care îl are acest calculator, pentru toate proiectele sau doar pentru acest
  proiect. Un asistent `store`, în text simplu, este semnalat. **Uită autentificarea** cere fiecărui
  asistent să uite autentificarea pentru adresa unui server (`git credential reject`); adresa
  depozitului la distanță al proiectului deschis este completată.
- **Program de comparare**, pentru *Deschide în programul de comparare*: vedeți
  [Deschiderea într-un program de comparare](#deschiderea-într-un-program-de-comparare).
- **Cheie SSH**: vedeți mai jos.
- **Dosarele în care git poate rula**, fiecare cu **Elimină**.

### Cheile SSH

Cu o cheie SSH, git se autentifică la GitHub, GitLab sau Forgejo fără parolă. **Setări → Git → Cheie
SSH** vă ajută s-o creați și s-o puneți la locul ei:

1. **Fișierul cheii**: se propune `~/.ssh/id_ed25519`, fișierul pe care ssh îl încearcă fără nicio
   configurare. ThIDE nu scrie niciodată peste un fișier de cheie existent; alegeți alt nume pentru
   o a doua cheie.
2. **Fraza de acces**, de două ori. Ea protejează fișierul cheii dacă cineva îl copiază. ThIDE
   rulează `ssh-keygen` (după calea lui completă) și îi transmite fraza de acces prin asistentul de
   autentificare al ThIDE, cum cere ssh fraza unei chei (`SSH_ASKPASS`). Fraza de acces nu apare
   niciodată în linia de comandă, unde alte programe ar putea-o citi, și nu este păstrată. Dacă acest
   `ssh-keygen` nu o preia așa, cheia este ștearsă din nou și vi se spune s-o creați într-un
   terminal. O cheie fără frază de acces se creează doar după ce confirmați.
3. **Creează cheia** face o cheie ed25519. Se arată **cheia publică**, cu **Copiază**. Ea se poate
   partaja.
4. Deschideți pagina de chei SSH a serviciului de găzduire (GitHub, GitLab, Codeberg sau introduceți
   adresa serverului Forgejo sau Gitea și **Deschide pagina de chei**), alegeți *Add key* (sau *New
   SSH key*), lipiți și salvați.
5. **Testează conexiunea**: introduceți o gazdă precum `github.com` (utilizatorul este `git`, dacă nu
   scrieți `utilizator@gazdă`, iar `gazdă:port` stabilește portul) și ThIDE rulează `ssh -T`. Fraza
   de acces sau o întrebare despre o cheie de gazdă pe care ssh nu a mai văzut-o se cer într-o
   fereastră. Când merge, se arată salutul serverului (care numește contul dumneavoastră).

## Renunțarea la modificări

**Renunță la modificări** pe un rând readuce un fișier la forma din ultimul commit, după ce întreabă.
Este oferit doar pentru fișierele pe care ultimul commit le are (modificate sau șterse); un fișier nou
nu este șters niciodată.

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

### Editorul de diferențe

Comparația se deschide în editorul de diferențe: fișierul din ultimul commit în stânga, fișierul de
acum în dreapta. Cele două părți rămân la același nivel: unde o parte are rânduri pe care cealaltă nu
le are, cealaltă arată un spațiu hașurat, astfel încât rândurile care se potrivesc sunt mereu unul
lângă altul. Trei feluri de modificare au trei culori, alese să rămână diferite și pentru cei cu
daltonism roșu-verde sau albastru-galben, în temele luminoasă, întunecată și cu contrast ridicat:

- un rând **adăugat** (îl are doar partea dreaptă): verde-albăstrui, cu **+** lângă numărul rândului;
- un rând **scos** (îl are doar partea stângă): portocaliu, cu **−**;
- un rând **editat** (textul vechi în stânga, cel nou în dreapta): mov, cu **~**. În interiorul lui,
  cuvintele scoase sunt marcate cu portocaliu și tăiate în stânga, iar cuvintele adăugate cu verde și
  subliniate în dreapta.

Modificarea curentă are un marcaj albastru plin lângă numerele de rând. În vizualizarea pe o coloană,
textul vechi și cel nou al unui rând editat sunt tot mov, cu − și + lângă ele.

- **▼ / ▲** (sau **F7** / **Shift+F7**) trec la modificarea următoare sau anterioară; bara de
  instrumente arată la care sunteți, de exemplu *Modificarea 2 din 5*.
- **Pe o coloană** arată o singură coloană în loc de două: rândurile scoase deasupra celor care le
  înlocuiesc, cu numerele de rând ale ambelor părți.
- Cele două părți derulează împreună.
- Când partea dreaptă este fișierul din proiect (Compară cu ultimul commit), îl puteți edita chiar
  acolo: modificările ajung în fila de editor a fișierului, deschisă în fundal dacă nu era deschisă,
  deci se anulează, se marchează ca nesalvate și se salvează în mod obișnuit. **Salvează** (sau
  **Ctrl+S**) salvează fișierul. Modificările făcute în fila de editor apar și în editorul de
  diferențe.
- Dacă diferă doar sfârșiturile de rând (Windows și Linux), editorul de diferențe spune asta în loc
  să marcheze fiecare rând.

Editorul de diferențe este o fereastră separată, pe care o puteți ține deschisă lângă fereastra
principală. Îl folosesc și diferențele din Istoric și comparația oferită când un fișier s-a schimbat
pe disc (acestea doar pentru citire).

### Deschiderea într-un program de comparare

**Deschide în programul de comparare** deschide aceleași două versiuni într-un program de comparare
propriu. Se găsește în bara de instrumente a editorului de diferențe, pe fiecare rând din panoul
Control versiuni și pe fiecare fișier al unui commit din Istoric.

Programul se alege în **Setări → Git → Program de comparare** sau cu **Program de comparare…** din bara
de instrumente a editorului de diferențe, care deschide acea setare. Prima dată când editorul de
diferențe se deschide pe un calculator care are și alte programe de comparare, o bară în partea de sus
le numește o singură dată, cu același buton.

- **Primul găsit** (implicit): TortoiseGitMerge, TortoiseMerge, WinMerge, Beyond Compare, Meld,
  KDiff3 sau Visual Studio Code, căutate în dosarele obișnuite de instalare și în PATH.
- Unul dintre programele găsite, după nume (calea lui este afișată).
- **Unealta de comparare a git**, când `diff.tool` este setat în configurația git: ThIDE rulează
  `git difftool`.
- **Linie de comandă**: una proprie, de exemplu `meld {left} {right}`. `{left}` și `{right}` sunt
  cele două fișiere, `{leftTitle}` și `{rightTitle}` numele lor. Programul este pornit direct, nu
  printr-un shell, deci numele cu spații nu sunt o problemă.

O versiune dintr-un commit se scrie într-un dosar temporar privat, doar pentru citire, și se șterge
când închideți programul de comparare. Dacă ThIDE se închide primul, fișierele rămân cât timp
programul este deschis, iar o pornire ulterioară a ThIDE le șterge după ce acesta a fost închis. Unele
programe predau o comparație nouă unei ferestre proprii deja deschise și se opresc imediat; fișierele
lor sunt șterse tot la o pornire ulterioară. Fișierul din proiect este transmis ca atare. Un program nu este luat niciodată din dosarul
proiectului, astfel încât un fișier dintr-un proiect primit nu se poate da drept programul de
comparare.

## Marcajele de modificare din editor

Într-un depozit, editorul marchează rândurile care diferă de ultimul commit, într-o fâșie îngustă
chiar la stânga textului:

| Marcaj | Înțeles |
|---|---|
| bară verde | rânduri adăugate |
| bară albastră | rânduri schimbate |
| triunghi roșu | rânduri șterse în acest loc |

Marcajele urmează ce scrieți (la scurt timp după ce vă opriți) și sunt calculate în fundal, astfel
încât fișierele mari rămân rapide. Un clic pe un marcaj arată rândurile cum erau în ultimul commit,
cu **Readu varianta din ultimul commit** pentru a le pune înapoi. Este o singură editare în editor:
**Ctrl+Z** o anulează.

De la tastatură, **F7** și **Shift+F7** duc la modificarea următoare sau anterioară și o arată acolo,
cu **Readu varianta din ultimul commit** selectat: **Enter** o readuce, **Escape** închide. Meniul
contextual al editorului (tasta Meniu sau **Shift+F10**) are **Arată modificarea de pe acest rând** și
**Readu varianta din ultimul commit** pentru rândul cu cursorul.

## Autorii liniilor (blame)

**Git → Autorii liniilor (blame)**, meniul de clic dreapta al filei din editor sau paleta de
comenzi arată, pentru un fișier, o coloană la stânga numerelor de rând cu commitul care a schimbat
ultima dată fiecare grup de rânduri, data și autorul lui. Țineți mouse-ul deasupra pentru mesajul
commitului; un clic arată commitul în [Istoric](#istoricul). Rândurile schimbate și fără commit arată
*Încă fără commit*; merge și cu modificări nesalvate. Aceeași comandă ascunde din nou coloana. De la
tastatură, **Arată commitul acestui rând** din meniul contextual al editorului sau din paleta de
comenzi arată commitul rândului cu cursorul; elementul de meniu numește commitul, data și autorul.

## Istoricul

**Git → Istoric** deschide vizualizarea Istoric (implicit jos), cu commiturile depozitului, cele mai
noi primele. **Istoricul fișierului** arată doar commiturile care au schimbat un fișier sau un dosar:
clic dreapta pe fișier sau dosar în Explorator, clic dreapta pe o filă din editor sau **Git →
Istoricul fișierului** pentru fișierul activ. Istoricul unui fișier îl urmărește și după redenumiri.
**Tot depozitul** revine la toate commiturile. Commiturile mai vechi se citesc pe măsură ce derulați.

Selectați un commit pentru a vedea mesajul lui complet, autorul, data și fișierele schimbate. Dublu
clic pe un fișier (sau clic dreapta → **Arată modificările**) deschide diferențele acelui fișier din
commit în editorul de diferențe. În istoricul unui fișier, dublu clic pe un commit arată direct
diferențele fișierului.

Pentru commitul selectat:

- **Revert**: face un commit nou care îl anulează (vezi [Revert pentru un commit](#revert-pentru-un-commit)).
  Se oferă pentru commiturile ramurii curente.
- **Etichetă…**: numește commitul cu o etichetă (vezi [Etichetele](#etichetele)).
- **Ramură nouă…**: pornește o ramură de la acest commit (vezi [Ramurile](#ramurile)).
- **Copiază hash-ul**: pune identificatorul complet al commitului în clipboard.
- **Ce s-a schimbat de la acest commit**: raportul topografic de la acest commit până la ultimul
  commit al ramurii. Ctrl+clic pe un al doilea commit, iar butonul devine **Ce s-a schimbat între
  aceste commituri** (vezi [Ce s-a schimbat](#ce-s-a-schimbat)).
- **Compilează cum era aici**: compilează proiectul cum era la acest commit și îl compară cu cel de
  azi (vezi [Proiectul așa cum era](#proiectul-așa-cum-era)).

Fișierele unei îmbinări se compară cu primul ei părinte.

### Graficul

În stânga listei, fiecare commit este un semn pe o linie, iar linia coboară spre commitul pe care se
bazează. Cât timp s-a lucrat pe rând, este o singură linie. Acolo unde doi oameni au lucrat în același
timp sau pe ramuri separate, liniile se despart și se întâlnesc din nou la îmbinare.

- Fiecare coloană are culoarea și semnul ei (cerc, pătrat, romb, triunghi), o **îmbinare** are semnul
  gol, iar commitul la care se află fișierele dumneavoastră are un inel în jur.
- Etichetele arată **ramurile** și **etichetele git** de la un commit: o bifurcație pentru o ramură de
  pe acest calculator, un nor pentru o ramură din depozitul la distanță, un semn de etichetă pentru o
  etichetă git. Ramura curentă este marcată cu ●.
- **↑** marchează un commit care nu este încă în niciun depozit la distanță (netrimis), **↓** unul pe
  care ramura la distanță îl are, iar ramura dumneavoastră nu l-a primit încă (neadus).
- Țineți indicatorul pe un rând ca să citiți același lucru în cuvinte. Cititoarele de ecran îl citesc
  odată cu rândul.

**Ramura curentă** arată ce conține ramura curentă și ce o așteaptă în depozitul la distanță; alegeți
**Toate ramurile** pentru a vedea toate ramurile și etichetele. Ramura curentă păstrează coloana din
stânga. ThIDE ține minte alegerea pentru fiecare proiect.

Lista de alături stabilește ordinea: **Pe ramuri** ține la un loc commiturile aceleiași linii de lucru,
**După dată** le arată întâi pe cele mai noi, indiferent de ramură. În ambele cazuri, niciun commit nu
apare deasupra unuia care se bazează pe el.

### Filtrarea istoricului

**Filtru** deschide trei casete: un **fișier sau dosar** (o cale din proiect), un **autor** (o parte din
nume sau din adresa de e-mail) și **text din mesaj**. Un commit se arată când corespunde tuturor
casetelor completate. Majusculele și diacriticele nu contează: *stefan* găsește *Ștefan*. Rândul de
dedesubt spune câte commituri se arată.

Cu un filtru pus, o linie continuă înseamnă tot „se bazează direct pe”. O **linie întreruptă** trece
peste commituri pe care filtrul le lasă deoparte. **Golește** golește casetele, iar închiderea
rândului **Filtru** scoate filtrele.

## Ce s-a schimbat

Vizualizarea **Ce s-a schimbat** (implicit jos; și din **Git → Ce s-a schimbat**) spune ce au făcut
niște commituri datelor topografice:

- totalurile: topografii noi, modificate și șterse; vize adăugate, șterse și corectate, cu lungimea
  lor; lungimea netă; stații adăugate și mutate;
- câte un rând pentru fiecare topografie, cu echipa și datele ei;
- câte un rând pentru fiecare membru al echipei: vizele și lungimea adăugate (după rândurile `team`
  ale centrelinelor în care sunt vizele noi) și în ce topografii;
- câte un rând pentru fiecare commit (ultimele 50; totalurile acoperă tot intervalul), fără
  îmbinări;
- punctele fixe adăugate, modificate sau șterse, fișierele atinse și fișierele care nu s-au putut
  citi.

După o sincronizare sau o aducere care a adus munca colegilor, o notificare oferă **Vezi ce s-a
schimbat**; butonul **Ultima sincronizare** din vizualizare arată din nou acel raport. Din Istoric,
alegeți **Ce s-a schimbat de la acest commit** sau selectați două commituri și alegeți **Ce s-a
schimbat între aceste commituri**.

Ce a adus ultima sincronizare se păstrează pentru fiecare proiect, deci **Ultima sincronizare** și
**Galerii noi** îl au și după ce ThIDE repornește. Este evidența acestui calculator, în
`.thide/git-last-sync.json`, ținută în afara git prin `.git/info/exclude` al depozitului, deci nu
intră niciodată într-un commit. Când commiturile ei nu mai sunt în istoria depozitului (istoria a fost
rescrisă pe server sau proiectul a fost clonat din nou), ThIDE o uită până la următoarea
sincronizare.

Lungimile se numără ca în Therion: radierile, vizele duplicate și cele de suprafață nu intră. O viză
scrisă invers este aceeași viză. O stație *mutată* este una a cărei poziție, calculată viză cu viză
de la o stație comună celor două versiuni, s-a schimbat cu mai mult decât toleranța din **Setări →
Git**.

**Exportă Markdown…** salvează raportul ca fișier Markdown (de pus în notele clubului sau pe un
forum); **Exportă CSV…** salvează tabelele pentru un program de calcul tabelar (numere cu punct).

### Galeriile noi în Vizualizatorul 3D și în Previzualizare drumuire

Vizele pe care raportul le arată ca adăugate sunt desenate încă o dată peste modelul 3D și peste
Previzualizare drumuire, mai groase, în verdele rândurilor adăugate (un verde albăstrui, care se
distinge și pentru cei care nu deosebesc culorile), peste un contur închis sau deschis; vizele scoase
sunt întrerupte, în portocaliul rândurilor scoase. Butonul **Galerii noi** din ambele bare de
instrumente pornește și oprește evidențierea pentru amândouă, iar o legendă spune câte vize și câți
metri sunt noi. Dacă nu este afișat niciun raport, la pornire se folosește ce a adus ultima
sincronizare sau aducere.

Pe rândul unei topografii sau al unui membru al echipei din raport, **Arată în 3D** deschide
Vizualizatorul 3D și încadrează acele vize. Vizualizatorul 3D arată modelul compilat ultima dată:
când unele vize nu sunt în el, rândul de stare spune câte și vă cere să compilați din nou proiectul. O
viză este desenată cât timp ambele ei stații sunt pe ecran. Previzualizarea drumuirii desenează o viză
scoasă doar dacă ambele ei stații sunt încă în schiță.

## Proiectul așa cum era

ThIDE poate compila cu Therion o versiune mai veche a proiectului și îi poate pune lungimile și
hărțile lângă cele de azi. Porniți de la una dintre acestea:

- **Compilează cum era aici**, pentru un commit selectat în [Istoric](#istoricul);
- **Compilează cum era**, pentru o etichetă din **Git → Etichete…**;
- **Git → Compilează proiectul așa cum era…**, și din paleta de comenzi: alegeți o etichetă sau un
  commit recent ori scrieți un commit, o etichetă sau o ramură.

Când versiunea veche are mai multe thconfig-uri, ThIDE întreabă pe care să-l compileze și îl propune
pe cel activ, dacă exista atunci. Compilarea rulează în fundal, într-un dosar temporar. Fișierele
dumneavoastră, ultima compilare și proiectul deschis rămân cum sunt, iar dumneavoastră puteți lucra și
compila mai departe. Vizualizarea **Cum era** (implicit jos) arată progresul, cu **Renunță**, apoi:

- lungimea, topografiile, vizele și stațiile de atunci și de azi, cu diferența. Se arată două lungimi:
  cea calculată de ThIDE și cea raportată de Therion în jurnalul lui. Lungimea de azi dată de Therion
  vine din ultima compilare și este marcată când acea compilare este mai veche decât fișierele de azi.
  Therion își ia lungimea din Survex, așa că fără Survex instalat apare doar cea calculată de ThIDE;
- hărțile și modelele versiunii vechi, fiecare cu un buton care o deschide și, când proiectul de azi
  are același fișier, cu un buton pentru cea de azi. ThIDE spune când cea de azi este mai veche decât
  fișierele topografice de azi: compilați întâi proiectul, ca să comparați lucruri comparabile;
- ce s-a schimbat de atunci până azi, câte un rând pentru fiecare topografie, ca în
  [Ce s-a schimbat](#ce-s-a-schimbat);
- note despre tot ce s-a făcut altfel decât la o compilare obișnuită;
- fila **Jurnal**, cu ce a scris Therion.

Numerele de azi se citesc din fișiere așa cum sunt salvate. Fără Therion pe acest calculator,
numerele se arată oricum, fără hărți.

**Comenzile versiunii vechi.** Hook-urile, sarcinile și macrourile nu rulează niciodată. Când
fișierele vechi conțin linii `system` sau când `therion.ini` numește programe de rulat, ThIDE le
enumeră și întreabă: **Compilează fără ele** (alegerea obișnuită), **Rulează-le** sau **Renunță**. Nu
întreabă când aveți încredere în proiect, iar versiunea de azi rulează aceleași comenzi, cu scripturile
numite de ele neschimbate; o notă spune atunci că au rulat. Comenzile care rulează au drepturile
dumneavoastră și pot schimba fișiere din afara dosarului temporar.

**Ieșiri care duc în altă parte.** Un thconfig vechi poate scrie la o cale absolută, în `../` sau
printr-o legătură simbolică. Acele fișiere se scriu în dosarul temporar, iar o notă spune acest lucru.
Dacă ThIDE nu poate asigura asta, nu compilează.

**Fișiere lipsă.** Git poate să nu aibă tot ce îi trebuie versiunii vechi: fișiere ignorate sau
niciodată adăugate, fișiere din afara depozitului, fișiere păstrate cu Git LFS și nedescărcate,
submodule. ThIDE îl numește pe fiecare, cu fișierul și linia care îl cer, și nu pornește Therion când
lipsește un fișier necesar; **Compilează oricum** îl pornește totuși. O scanare sau o schiță care
lipsește este doar notată. Un fișier din afara depozitului care există pe acest calculator este citit
așa cum este azi, cu o notă.

Dosarul temporar se șterge cu **Elimină**, când compilați altă versiune veche, deschideți alt proiect
sau închideți ThIDE (sau, dacă ThIDE s-a oprit neașteptat, la o pornire ulterioară).

## Ramurile

O ramură este o linie de lucru separată, de exemplu ridicarea topografică dintr-o expediție, ținută
deoparte până la îmbinare. **Git → Ramuri…** arată ramurile de pe acest calculator și pe cele din
depozitul la distanță (cea curentă este marcată cu ●), ce urmează fiecare, dacă este deja îmbinată și
ultimul ei commit. De acolo:

- **Treci pe ea** face ramura curentă: fișierele proiectului trec la versiunea acelei ramuri. O
  ramură care există doar în depozitul la distanță primește o ramură locală cu același nume care o
  urmează.
- **Nouă…** (și **Git → Ramură nouă…**, sau **Ramură nouă…** în Istoric) pornește o ramură de la
  ultimul commit sau de la commitul ales în Istoric; cere un nume și dacă să treceți pe ea acum.
- **Șterge** elimină, după ce întreabă, o ramură de pe acest calculator care este deja îmbinată. O
  ramură cu commituri neîmbinate nicăieri este păstrată, iar ThIDE spune de ce.

Cel mai rapid este clicul pe ramura din bara de stare: apare un meniu cu ramurile pe care puteți
trece.

ThIDE nu mută niciodată munca pe altă ramură fără să întrebe. Dacă un editor are modificări
nesalvate sau unele fișiere au modificări fără commit, le arată și propune **Pune munca deoparte și
schimbă**: fișierele deschise se salvează, toate modificările fără commit se pun deoparte (vezi
[Punerea deoparte a muncii](#punerea-deoparte-a-muncii)), apoi se schimbă ramura. După aceea ThIDE
propune să readucă munca pe ramura nouă; dacă refuzați, rămâne în **Munca pusă deoparte** pentru mai
târziu. Fără punerea deoparte, nu se schimbă nimic.

După schimbare, fișierele deschise se reîncarcă, proiectul se reindexează și, ca după o aducere,
dacă proiectul este de încredere și hook-urile, sarcinile sau macrourile din `.thide` diferă pe ramura
nouă, ThIDE cere din nou încrederea (vezi [Când s-a schimbat automatizarea
proiectului](#când-s-a-schimbat-automatizarea-proiectului)).

## Jurnalul Git

**Git → Jurnal Git** deschide un panou jos care listează fiecare comandă git rulată de ThIDE: ora,
operația din care a făcut parte (sincronizare, commit, schimbarea ramurii, punerea deoparte a muncii,
etichetă nouă, revert pentru un commit, import din fișier, combinarea adăugărilor…), linia de comandă,
codul de ieșire și cât a durat. O comandă care nu ține de nicio operație este numită după comanda git
însăși, ca în *Altele (git config)*. **▸** pe un rând arată dosarul în care a rulat și ce a scris git (mesajele
lui și începutul ieșirii). Parolele, tokenurile și cheile askpass sunt înlocuite cu `***` înainte să
fie păstrat ceva, inclusiv o parolă scrisă în adresa unui depozit la distanță.

- **Operație** arată comenzile unei singure operații; **Doar eșuate** pe cele care nu au reușit.
- **Rulări în fundal**: reîmprospătările de stare și istoric pe care ThIDE le rulează singur sunt
  ascunse dacă nu bifați (una eșuată se arată mereu).
- **Copiază** copiază rândurile selectate (sau toate cele afișate), cu ieșirea git; **Copiază tot**
  toate rândurile afișate; **Golește** golește jurnalul.

Jurnalul păstrează ultimele 500 de comenzi, doar în memorie. Când cereți ajutor pentru o problemă
git, o copie a comenzii eșuate de aici spune exact ce a făcut git.

Pentru o evidență mai lungă, bifați **Scrie într-un fișier fiecare comandă git pe care o rulează ThIDE**
la **Fișier jurnal git** în **Setări → Git** (dezactivat implicit). Fiecare comandă este adăugată la
sfârșitul fișierului în aceeași formă ca la **Copiază**, cu același `***` în locul parolelor și
tokenurilor; o rulare în fundal reușită este scrisă fără ieșirea ei. ThIDE nu scurtează și nu șterge
niciodată fișierul, deci ștergeți-l dumneavoastră când devine mare. Lăsați calea goală pentru
`logs/git.log` din dosarul de setări ThIDE sau alegeți alt fișier cu **Răsfoiește…**. Dacă fișierul nu
poate fi scris (o unitate lipsă, fără permisiune), ThIDE spune asta o dată și git continuă ca de obicei.

## Asistentul și git

Asistentul AI (vedeți [Extensibilitate](20-extensibility.md#asistenți-ai-mcp)) poate citi starea git a
proiectului cu două unelte care nu schimbă nimic: `vcs_status` arată ramura, ramura din amonte, cât
este înainte sau în urmă (la ultima preluare: unealta nu preia nimic) și fișierele schimbate din
dosarul proiectului; `vcs_diff` arată modificările față de ultimul commit (fișierele așa cum sunt
salvate pe disc), dintre două commituri, ramuri sau etichete, ori pentru un singur fișier, cu un rezumat
al celor schimbate în datele topografice înaintea textului diferențelor. Ele rulează git numai într-un dosar
în care ați ales **Permite git aici**, nu scriu nimic (nici măcar indexul git) și văd doar dosarul
proiectului, chiar și când depozitul este mai mare. Serverul separat `therion-mcp`, pe care îl pornesc
alte programe AI, acceptă același răspuns pentru exact acel dosar, pentru aceste două unelte și nimic
altceva. Ce poate trimite asistentul modelului se aplică și
răspunsurilor lor, ca oricărui alt răspuns: vedeți alegerile despre date din
[Extensibilitate](20-extensibility.md#asistenți-ai-mcp).

## Când nu se arată ceva

- *Nimic legat de git*: dosarul nu se află într-un depozit git.
- *git negăsit*: instalați git sau indicați calea lui în **Setări → Unelte externe**.
- *git prea vechi*: actualizați git la 2.25 sau mai nou.
- *eroare git*: git a refuzat, iar panoul arată mesajul lui cuvânt cu cuvânt. Unul frecvent pe un
  disc partajat sau copiat este *detected dubious ownership*; mesajul lui git spune ce comandă
  `git config` face dosarul sigur.
- *offline*: depozitul la distanță nu a putut fi contactat. Verificați rețeaua (sau că stickul USB
  este conectat) și sincronizați din nou.
- *Preluarea la deschidere cere autentificare*: depozitul la distanță cere o parolă, ceea ce
  preluarea la deschidere nu face niciodată. Apăsați **Preia (fetch)** sau **Sincronizează** ca să vă
  autentificați.
- *Permission denied (publickey)*: cheia SSH nu este acceptată. Verificați că cheia publică este
  adăugată în contul de pe server și că cheia este încărcată în agentul SSH.
- *Ceva a eșuat și mesajul este scurt*: **Git → Jurnal Git** arată comanda, codul de ieșire și tot ce
  a scris git.
