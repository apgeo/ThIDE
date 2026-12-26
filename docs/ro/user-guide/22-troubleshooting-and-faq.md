# 22. Depanare și întrebări frecvente

> [← Înapoi la pagina principală a Ghidului utilizatorului](README.md)

Întrebări frecvente și soluții. Dacă ceva de aici nu corespunde cu ce vedeți, aplicația este în stadiul
alpha și este posibil ca lucrurile să se fi mutat — consultați [Despre acest ghid](about-this-guide.md)
pentru a afla cum să raportați sau să corectați o astfel de neconcordanță. Pentru o descriere a configurației generată de aplicație
(versiuni, unelte detectate, căi), folosiți **Ajutor → Informații de depanare** și
**Copiază în clipboard**.

## Configurare și unelte

**„Therion nu a fost găsit” când compilez.**
ThIDE nu include Therion. Pe Windows, apăsați **Instalează Therion pentru mine** în notificare: ThIDE
descarcă Therion, îl verifică și îl instalează doar pentru dumneavoastră. Pe Linux și macOS,
notificarea vă dă comanda și o poate rula într-un terminal. Dacă Therion este deja instalat, setați-i calea în **Setări →
Unelte externe** și apăsați **Testează**. Vedeți [Instalare](02-installation-and-setup.md).

**Vizualizatorul 3D este gol sau afișează „indisponibil”.**
1. Activați-l: **Setări → Vizualizare → Vizualizator 3D încorporat**.
2. Asigurați-vă că există un motor web — Windows: WebView2 (inclus în Windows 11 / Edge modern);
   Linux: `apt install libwebkit2gtk-4.1-0`; macOS: inclus.
3. Dacă tot nu se afișează, folosiți butonul **Deschide modelul extern (Loch / Aven)** al panoului. Referință:
   [docs/3d-viewer.md](../../3d-viewer.md).

**„Mapiah nu a fost găsit.”**
Apăsați **Instalează Mapiah pentru mine** în acel dialog: ThIDE descarcă cea mai nouă versiune Mapiah
testată cu el, o verifică și o instalează doar pentru utilizatorul dumneavoastră (pe Windows,
programul de instalare al Mapiah cere drepturi de administrator). Sau instalați Mapiah singur și
setați calea `mapiah` în **Setări → Unelte externe**. Vedeți
[Actualizări Mapiah](19-settings-and-preferences.md#actualizări-mapiah).

**Loch / Aven nu se deschid.**
Setați-le căile în **Setări → Unelte externe**; ThIDE verifică locațiile uzuale de instalare, dar nu
poate ghici una personalizată.

## Compilare

**Compilarea eșuează cu o eroare de dosar lipsă.**
Lăsați activată opțiunea **Creează dosarele de ieșire lipsă înainte de compilare**
([Setări → Compilare și ieșire](19-settings-and-preferences.md#compilare-și-ieșire)).

**Compilarea eșuează și ThIDE spune că Therion instalat este mai vechi decât cel pe care îl urmează.**
ThIDE urmează Therion 6.4.2. Când o compilare eșuează și Therion instalat este mai vechi, ThIDE adaugă
acest sfat (`TH_BUILD_004`): dacă eroarea numește o comandă, o opțiune sau un indicator pe care Therion
nu îl cunoaște, de exemplu `shotattr`, instalați Therion 6.4.2 sau mai nou de pe
[site-ul Therion](https://therion.speleo.sk/) sau prin
[Actualizări Therion](19-settings-and-preferences.md#actualizări-therion). Proiectele care nu folosesc sintaxa nouă se compilează
în continuare cu versiunea mai veche.

**Therion se oprește la `convert-path` sau `identify-path` din therion.ini.**
Therion 6.4.1 citește singur imaginile și nu mai cunoaște aceste două comenzi de inițializare, așa că un
`therion.ini` care încă setează una dintre ele oprește fiecare rulare. ThIDE vă spune acest lucru
(`TH_BUILD_005`): ștergeți acea linie.

**Îmi tot cere să salvez înainte de compilare.**
Aceasta este întrebarea pentru fișierele nesalvate. Activați **Salvează automat fișierele modificate
înainte de compilare** ca să o evitați, sau alegeți pur și simplu **Salvează și compilează**.

**Rezultatele par vechi / a apărut un banner „învechit”.**
Un fișier de intrare este mai nou decât rezultatele (acest lucru rămâne valabil și după o repornire,
pentru că se bazează pe ora modificării fișierelor) sau ultima compilare a eșuat. **Compilare → Recompilează**. Panoul
[Fișiere generate](10-compiling-and-output.md#rezultatele-panoul-fișiere-generate) marchează
rezultatele învechite.

## Cifre și model

**Lungimea/adâncimea din ThIDE nu corespund cu cele din Therion.**
Este de așteptat. Analizele și previzualizările din aplicație sunt de **calitate de previzualizare**
(fără compensarea buclelor), pentru un răspuns instantaneu. **Therion rămâne sursa de referință** pentru
valorile compensate — compilați pentru cifrele reale.
Vedeți [Concepte de bază](04-core-concepts.md#graful-de-obiecte-modelul-semantic).

**Avertisment „Topografie deconectată” (TH_SEM_015) pe date pe care le consider corecte.**
Porțiunea nu este legată de rețeaua principală *și* nu este georeferențiată. Fie adăugați `equate`-ul
lipsă pentru a o lega, fie aplicați-i un `fix`. Dacă este ancorată doar printr-un `fix` simplu (fără
sistem de coordonate) și acest lucru vă convine, activați **Un fix local (fără cs) ancorează o topografie
deconectată** în [Setări → Vizualizare](19-settings-and-preferences.md#vizualizare) (grupul
*Diagnostice*). Colorați [Previzualizarea drumuirii](11-viewers.md#previzualizarea-drumuirii) **după Componentă**
pentru a vedea porțiunea izolată.

**Calculatorul de declinație afișează „Niciun model magnetic încărcat”.**
Puneți un `WMM.COF` (NOAA, domeniu public) în dosarul de setări al ThIDE (panoul indică calea exactă) sau
folosiți **Încarcă model…**. Vedeți
[Calculatoare](18-calculators.md#calculator-de-declinație).

## Performanță

**Totul merge greu pe un proiect mare.**
- Treceți proiectul pe profilul **Proiect mare** sau **Resurse puține** (**Ajutor → Performanță…**;
  vedeți [Profiluri de performanță](19-settings-and-preferences.md#profiluri-de-performanță)).
  ThIDE îl sugerează singur când proiectul este mare sau interfața se blochează pe el.
- Pagina **Performanță** arată și ce a ținut interfața ocupată — o deschideți din **Ajutor →
  Performanță…** sau cu un clic pe **Lent** în bara de stare.
- Dezactivați previzualizările/analizele pe care nu le folosiți
  ([Setări → Vizualizare](19-settings-and-preferences.md#vizualizare), inclusiv grupul *Analiză
  topografică*).
- Lăsați dezactivate **Validează la tastare** și **Compilează la salvare**.
- Reduceți limitele din **Performanță** și **Timp maxim de încărcare la pornire**
  ([Setări → Performanță](19-settings-and-preferences.md#performanță)).
- Restrângeți domeniul pentru **Ctrl+P** la thconfig-ul activ
  ([Setări → Spațiu de lucru](19-settings-and-preferences.md#spațiu-de-lucru)).

**Un singur fișier uriaș nu este evidențiat sau analizat.**
A depășit o limită de mărime. Folosiți bannerul din fișier **Evidențiază oricum / Analizează oricum**
sau măriți limitele în Setări → Performanță.

## Fiabilitate și siguranță (ce faceți când ceva nu merge)

ThIDE face tot posibilul să nu vă piardă munca:

- **Recuperare după blocare / mod sigur.** Dacă aplicația s-a închis neașteptat cu modificări
  nesalvate, la următoarea pornire apare, fixat deasupra editorului, un **banner de recuperare** care
  numește fișierele ale căror modificări nesalvate au fost păstrate, cu **Restaurează** pentru a le
  readuce conținutul și **Șterge copiile** pentru a renunța la ele (întreabă înainte de a le șterge).
  Rămâne afișat până răspundeți, așa că nu poate fi ratat nici pe un ecran mic.
- **Banner de modificare externă.** Dacă un fișier deschis se modifică pe disc (alt program, o operație
  `git`, Mapiah), ThIDE afișează un banner: **Reîncarcă** (preia versiunea de pe disc), **Compară**
  (diferențe alăturate), **Păstrează versiunea mea (salvează)** (scrie versiunea dumneavoastră peste cea
  de pe disc) sau **Închide**. Reîncărcarea unui fișier cu editări nesalvate cere mai întâi confirmare
  (*Reîncărcarea va renunța la modificările nesalvate*). Nu vă suprascrie niciodată modificările pe
  tăcute. O modificare care atinge doar permisiunile fișierului nu afișează niciun banner.
  (Reîncărcarea automată a fișierelor modificate extern este o opțiune din
  [Setări → Performanță](19-settings-and-preferences.md#performanță).)
- **Istoricul local.** Dacă îl porniți, fiecare salvare păstrează versiunea anterioară a fișierului, cu sau fără git.
  **Fișier → Istoric local…** le compară și le restaurează, iar **Fișier → Fișiere șterse sau
  redenumite…** readuce un fișier care nu mai există. Vedeți [Istoricul local](27-local-history.md).
- **Confirmare la ștergere.** Ștergerea unui fișier din Exploratorul spațiului de lucru cere mai întâi
  confirmare (coș de gunoi sau ștergere definitivă).
- **Uneltele care modifică mai multe fișiere pot fi anulate.** Redenumirea, Înlocuiește în fișiere,
  Ieșire nouă, Leagă un fișier de topografie, Renumerotează stațiile, Formatează toate fișierele,
  Normalizează proiectul și *Corectează toate* scriu direct pe disc fișierele care nu sunt deschise;
  **Editare → Anulează modificarea din mai multe fișiere** le readuce pe toate
  ([detalii](05-interface-tour.md#anularea-unei-unelte-care-a-scris-în-mai-multe-fișiere)).
- **Protecții la deschidere.** Fișierele binare sau prea mari cer confirmare înainte de a fi deschise ca
  text (**Deschide oricum**), ca să nu încărcați din greșeală un bloc uriaș de date.

## Aranjament și interfață

**Un panou a dispărut / aranjamentul meu e haotic.**
**Vizualizare → Aranjament → Restaurează aranjamentul implicit**. Comutați orice panou individual din meniul
**Vizualizare** sau din Paleta de comenzi. Editările nesalvate sunt scrise în datele de recuperare după
blocare înainte ca aranjamentul să fie reconstruit.

**Am închis o filă din greșeală.**
**Fișier → Redeschide fila închisă**.

**Unde sunt stocate setările mele?**
În dosarul de setări al ThIDE (`%AppData%\ThIDE` pe Windows, `~/.config/ThIDE` pe Linux) — preferințe,
scurtături de tastatură, indexul de simboluri, conținuturile pentru recuperare după blocare, pluginuri și
fișierele însoțitoare ale proiectelor. Vedeți
[Instalare](02-installation-and-setup.md#6-unde-își-stochează-thide-setările).

## Tot nu ați rezolvat?

- Verificați panoul **Jurnal** (**Vizualizare → Jurnal**) pentru erori apărute în fundal.
- Copiați informațiile din **Ajutor → Informații de depanare** și includeți-le în orice raport de eroare.
- Consultați documentele de referință din [`docs/`](../../README.md) și **Cartea Therion** inclusă
  (**Ajutor → Cartea Therion**).

---

[← Înapoi la pagina principală a Ghidului utilizatorului](README.md)
