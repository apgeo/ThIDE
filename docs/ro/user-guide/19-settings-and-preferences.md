# 19. Setări și preferințe

> [← Înapoi la pagina principală a Ghidului utilizatorului](README.md)

Deschideți fereastra de setări cu **Setări → Preferințe…** (**Ctrl+,** sau *Preferințe…* din Paleta de
comenzi); **Setări → Scurtături tastatură…** o deschide direct la lista de scurtături. Fereastra are o
**casetă de căutare** (*Caută în setări…*) — tastați pentru a sări la orice opțiune. Secțiunile (paginile)
din lateral grupează opțiunile; această pagină le parcurge pe fiecare, iar restul ghidului indică o pagină
sub forma **Setări → Vizualizare** (și **Setări → Vizualizare → Scanare manager media** pentru un control
de pe ea). Modificările se aplică cu **OK**; **Renunță** (sau Esc) le anulează.

Majoritatea funcțiilor sensibile la performanță au aici un comutator explicit de activare/dezactivare,
astfel încât să puteți regla ThIDE pentru un proiect mic și ordonat sau pentru un sistem uriaș cu mai
multe peșteri.

## General

| Setare | Note |
|---|---|
| **Redeschide fișierele din sesiunea anterioară la pornire** | Restaurează filele deschise. |
| **Afișează pagina de bun venit la pornire** | Pagina de start [Bun venit](03-getting-started.md). |
| **Limbă** | English / Română (și din **Vizualizare → Limbă**). Meniurile, panourile și mesajele își schimbă limba când apăsați OK; câteva etichete din listele deja deschise se actualizează după o repornire. |
| **Salvare automată** | Dezactivată · **După o întârziere** (setați secundele) · **La pierderea focalizării**. |
| **Înregistrează utilizarea anonimă & rapoartele de eroare** | **Dezactivat implicit.** Când este activat, evenimentele sunt scrise în `telemetry`, în dosarul de setări al ThIDE, și **nu părăsesc niciodată calculatorul dumneavoastră** — totul rămâne local. |

## Temă & culori

- **Tema aplicației:** Implicit sistem · Luminoasă · **Întunecată** (adaptează atât controalele, cât și
  culorile de sintaxă ale editorului).
- **Folosește culori de sintaxă personalizate** — înlocuiește paleta cu propriile valori `#RRGGBB`
  pentru cuvânt-cheie, identificator, număr, șir, comentariu, opțiune, punctuație (fiecare cu o mostră
  actualizată pe loc).

## Editor

| Setare | Note |
|---|---|
| **Dimensiune font**, **Dimensiune indentare** | Textul editorului și indentarea. |
| **Arată numerele de linie**, **Evidențiază linia curentă** | Ajutoare de afișare. |
| **Convertește taburile în spații** | Stilul de indentare. |
| **Formatează documentul la salvare** | Reindentează după imbricarea blocurilor la fiecare salvare. |
| **Arată o previzualizare înainte de a aplica redenumirea unui simbol** | Lista de confirmare a redenumirii cu F2. |
| **Validează la tastare (fișier + întregul proiect)** | Revalidare completă la o pauză în tastare, nu doar la salvare. **Dezactivat implicit** — poate fi costisitor în spațiile de lucru mari. |
| **Necesită dublu-clic pentru a merge la definiție (sau Ctrl+clic pentru navigarea dintr-un singur clic)** | Activat: un singur clic plasează cursorul, dublu-clicul navighează. Dezactivat: un singur clic navighează ca un hyperlink. Ctrl+clic navighează întotdeauna. |

## Funcții editor

O secțiune proprie în bara laterală: câte o casetă de bifare pentru fiecare îmbunătățire a editorului
(completare, ajutor pentru semnătură, minihartă, antete fixe, cale de navigare, vizualizarea definiției,
editor împărțit/comparare, mostre de culoare, spații albe, Enter inteligent, fragmente de cod…). Dezactivați orice vi se pare deranjant.
**O funcție afișată în gri aici a fost dezactivată la compilarea aplicației** și nu poate fi activată din
această fereastră.

## Performanță

Limite care mențin aplicația receptivă și la peșterile mari:

| Setare | Efect |
|---|---|
| **Linii maxime de evidențiere / Dimensiune maximă de evidențiere (KB)** | Peste această limită, evidențierea sintaxei și informațiile la trecerea mouse-ului sunt dezactivate pentru fișier. |
| **Linii maxime de analiză / Dimensiune maximă de analiză (KB)** | Peste această limită, un fișier nu este analizat și rămâne în afara grafului de obiecte. |
| **Stații maxime în căutare** | Limitează câte stații listează *Salt la simbol*. |
| **Timp maxim de încărcare la pornire (secunde)** | Bugetul de timp pentru redeschiderea fișierelor din ultima sesiune; restul sunt omise (și consemnate în jurnal). `0` = fără limită. |
| **Păstrează fișierele de proiect deja citite, pentru deschidere mai rapidă** | Un proiect pe care l-ați mai deschis se deschide mai repede: se recitesc doar fișierele modificate. Copiile rămân în dosarul cache de pe acest calculator (`%LocalAppData%\ThIDE\cache` pe Windows, `~/.cache/thide` pe Linux, `~/Library/Caches/ThIDE` pe macOS), cel mult 256 MB în total, și se șterg după 60 de zile fără utilizare. Dacă dezactivați opțiunea, copiile se șterg. |
| **Reîncarcă fișierele deschise modificate în afara editorului** | Preia automat editările externe. |
| **Actualizează graful de obiecte când fișierele se schimbă pe disc** | Menține analiza la zi cu modificările de pe disc. |

Fișierele individuale care ating o limită afișează un banner cu **Analizează oricum / Evidențiază oricum**,
ca să puteți trece peste limită de la caz la caz.

### Profiluri de performanță

Un **profil de performanță** este un set de comutatoare cu nume care oprește funcțiile cele mai
costisitoare pentru un proiect, fără să vă modifice setările. Îl alegeți din **Ajutor → Performanță…**.

| Profil | Ce oprește |
|---|---|
| **Standard** | Nimic: se aplică setările dvs. |
| **Proiect mare** | Verificarea întregului proiect în timpul tastării, pistele actualizate în timpul tastării, statisticile și graficele proiectului, filele de entități din Object Browser, căutarea TODO, căutarea fișierelor media, încărcarea modelului 3D după compilare, minimapa editorului. |
| **Resurse puține** | Tot ce oprește *Proiect mare*, plus: diagnosticele pentru tot proiectul (se listează doar fișierul deschis), previzualizarea liniei principale, previzualizarea hărții după compilare, ghidajele de indentare, Git fetch la deschiderea proiectului; și coboară limitele de colorare și de verificare la 10 000 de linii / 512 KB și 10 000 de linii / 256 KB. |

**Ce setări sunt în vigoare.** ThIDE le compune în straturi, fiecare având prioritate față de cel
dinainte:

1. valorile implicite ale aplicației;
2. **setările dvs.** — ce stabiliți în această fereastră; păstrate în `settings.json`;
3. **profilul implicit**, ales o singură dată pe pagina Performanță pentru toate proiectele fără
   profil propriu — *Standard*, *Proiect mare*, *Resurse puține* sau **Automat**: *Automat* folosește
   *Proiect mare* pentru un proiect mare (cel puțin 400 de fișiere, cel puțin 50 000 de stații sau o
   deschidere care a durat cel puțin 3 secunde) și *Standard* în rest. ThIDE ține minte ce proiecte au fost mari, așa că data
   viitoare un astfel de proiect se deschide de la început cu *Proiect mare*;
4. **profilul propriu al proiectului**, când alegeți unul pentru acest proiect pe pagina Performanță;
5. **modificările proprii ale proiectului**: un comutator pe care îl schimbați cât timp un profil este
   în vigoare se schimbă doar pentru acest proiect (pagina arată atunci profilul *cu modificările dvs.*).

Straturile 3–5 sunt păstrate tot în `settings.json`, pe dosar de proiect; în proiect nu se scrie
nimic. Trecerea de la un proiect la altul schimbă profilul în vigoare, dar nu vă rescrie setările,
iar fără un proiect deschis se aplică setările dvs. O setare marcată pe care o schimbați aici se schimbă doar
pentru proiectul deschis; **Folosește setarea mea**, de lângă ea, readuce valoarea dvs.
O setare controlată de un profil este marcată în această fereastră, iar pagina Performanță listează
tot ce schimbă profilul în vigoare.

**Sugestii.** Când se deschide un proiect mare, sau când interfața se blochează ori tastarea devine
lentă pe un proiect, ThIDE sugerează un profil mai ușor într-o notificare: **Aplică**, **Arată
detalii** (deschide pagina Performanță), **Nu acum** sau **Nu mai sugera pentru acest proiect**.
Sugerează cel mult o dată pe proiect într-o sesiune și doar dacă proiectul nu are deja acel profil.

**Pagina Performanță** (**Ajutor → Performanță…**) arată, pentru ultimele minute pe acest calculator,
de câte ori interfața a sacadat (peste 0,1 s), s-a blocat (peste 0,5 s) sau nu a răspuns (peste 2 s)
și cu ce era ocupată, funcțiile care au luat cel mai mult timp pe firul interfeței și în fundal, și cât
durează tastarea de la apăsarea unei taste până la următorul cadru. Înregistrează doar nume de funcții
și durate, niciodată nume sau conținut de fișiere, și le ține în memorie; o blocare de peste 2 secunde
se scrie și în jurnal. Când interfața s-a blocat în ultimele două minute, bara de stare arată
**Lent**; un clic pe ea deschide pagina. **Copiază în clipboard** pune raportul în clipboard, pentru un raport de
eroare.

## Spațiu de lucru

- **Salt la fișier (Ctrl+P): caută doar fișierele conectate la thconfig-ul activ** — dezactivat implicit.
  Când este dezactivat, Ctrl+P listează *toate* fișierele Therion din dosarul spațiului de lucru: întâi
  fișierele thconfig-ului activ, celelalte în gri și marcate „(nu este în *name*.thconfig)”. Când este
  activat, acele alte fișiere sunt omise, inclusiv cele recente și cele deschise. Vedeți
  [Navigare și căutare](08-navigation-and-search.md#deschiderea-fișierelor-și-comutarea-între-ele).

## Compilare și ieșire

| Setare | Note |
|---|---|
| **După o compilare reușită, deschide:** `.lox` / `.3d` / `.pdf` | Ce se deschide automat după o compilare; **Deschide fiecare ieșire corespunzătoare** sau doar prima. |
| **Compilează la salvare** | Compilare în fundal a thconfig-ului activ la salvare, cu o scurtă întârziere. Dezactivat implicit. |
| **Tastă rapidă de compilare la nivel de sistem** | **Doar Windows**, dezactivat implicit: Ctrl+Alt+B compilează chiar și când ThIDE nu este în prim-plan (cât timp e activat, combinația AltGr+B nu mai ajunge la celelalte programe). |
| **Creează dosarele de ieșire lipsă înainte de compilare** | Evită eșuarea Therion din cauza unui dosar inexistent. Activat implicit. |
| **Salvează automat fișierele modificate înainte de compilare** | Sare peste întrebarea de salvare. Dezactivat implicit. |

## Vizualizare

O singură secțiune cu trei grupuri — panourile de previzualizare, analizele și un comutator pentru
diagnostice.

**Panouri de previzualizare.** Activați/dezactivați previzualizările (care sunt doar pentru citire); dezactivarea uneia îi
ascunde panoul *și* intrarea din meniu (resetați aranjamentul sau reporniți pentru a închide un panou
deja deschis):

- **Previzualizare drumuire** (schița drumuirii în plan/profil).
- **Vizualizator de hărți în aplicație (PNG / SVG / PDF)** — plus **Afișează automat harta randată după o
  compilare** și **Afișează automat prima hartă la deschiderea spațiului de lucru**.
- **Vizualizator 3D încorporat** — plus **Vizualizator 3D:** *CaveView* (implicit) sau *LochViewer (nou)*,
  și **Afișează automat modelul 3D (.lox / .3d) după o compilare**.
- **Modul Geologie structurală**.
- **Deschide PDF-urile pe care faceți clic în vizualizatorul intern**.

Vedeți [Vizualizatoarele](11-viewers.md) și [Geologie structurală](15-structural-geology.md).

**Analiză topografică.** Dezactivați oricare dintre acestea în spațiile de lucru foarte mari, ca să nu
se mai facă aceste calcule la fiecare reconstruire a grafului:

- **Statistici de proiect, grafice, echipă, intrări & calitatea datelor** (filele din
  [Prezentare generală](13-survey-overview-and-analytics.md)).
- **Filele de entități din Navigator obiecte** (topografii, puncte fixe, echivalări, schițe, hărți,
  puncte, linii, suprafețe).
- **Scanare comentarii TODO / FIXME / QM**.
- **Scanare manager media** (`.xvi` referențiate + fișiere orfane de pe disc).
- **Recalculează registrul de piste pe măsură ce tastați** — reîmprospătare în timp real a
  [pistelor](14-leads-notes-and-metadata.md) din conținutul nesalvat. Activat implicit; dezactivați-l în
  spațiile de lucru uriașe.

**Diagnostice.**

- **Un fix local (fără cs) ancorează o topografie deconectată** — când este **dezactivat** (implicit), o
  porțiune ancorată doar printr-un simplu `fix 0 0 0` (fără sistem de coordonate) primește în continuare
  un avertisment (`TH_SEM_015`); activați-l pentru a trata orice fix ca ancorare și a suprima acel
  avertisment. Vedeți [Diagnostice](09-diagnostics-and-validation.md).

## Unelte externe

Aici îi indicați lui ThIDE unde se află Therion, Loch, Aven, Mapiah, Survex. Fiecare rând afișează
**Unealtă · Detectat · Versiune · Sursă · Suprascriere · Rezultat**. Setați o cale în **Suprascriere** și
verificați-o cu **Testează**: testul rulează calea din suprascriere (și vă spune dacă acea cale nu
există), nu copia detectată. Vedeți
[Instalare](02-installation-and-setup.md#4-indicați-i-lui-thide-uneltele-externe).

### Actualizări Therion

ThIDE vă poate anunța când Therion publică o versiune nouă și, pe Windows, o poate instala.

- **Când Therion publică o versiune nouă:** *Nu face nimic*, *Doar anunță* sau (pe Windows) *Oferă
  instalarea*, varianta implicită acolo. ThIDE contactează GitHub doar după ce sunteți de acord: la
  prima pornire, o notificare vă întreabă (**Verifică zilnic** / **Nu, mulțumesc**). După aceea
  verifică cel mult o dată pe zi. Nu trimite nimic despre dumneavoastră sau despre proiectele
  dumneavoastră.
- **Oferă doar versiuni testate cu ThIDE** (activat implicit): versiunile testate vin dintr-o listă
  din depozitul ThIDE. Când cea mai nouă versiune Therion nu este încă testată, este oferită cea mai
  nouă versiune testată.
- **Instalează … (netestat)** (Windows) instalează totuși cea mai nouă versiune, după un avertisment.
- **Verifică acum**, **Actualizează la …**, **Revino la …**, **Copiază comanda** și **Pagina
  versiunii** fac ce spun. O notificare despre o versiune nouă oferă și **Săriți peste această
  versiune**.

Therion publică un program de instalare doar pentru Windows, așa că ce face ThIDE depinde de sistem:

| Therion instalat | Ce face ThIDE |
|---|---|
| Pe Windows | Rulează programul de instalare al Therion în felul în care a fost instalat înainte: pentru toți utilizatorii (Windows cere drepturi de administrator) sau doar pentru dumneavoastră. |
| Deloc, pe Windows | Îl instalează doar pentru dumneavoastră, fără drepturi de administrator. Și o compilare care nu găsește Therion oferă acest lucru. |
| Din pachetele distribuției Linux sau cu Homebrew pe macOS | Arată comanda managerului de pachete, cu **Rulează într-un terminal** și **Copiază comanda**. Comanda rulează într-o fereastră de terminal a sistemului, care vă cere parola; ThIDE nu o vede niciodată. Cu `apt` spune și dacă sursele de pachete au deja versiunea nouă; adesea apare acolo după câteva luni. |
| Compilat sau copiat de dumneavoastră (Linux, macOS) ori o cale setată în **Suprascriere** | Nimic: deschide pagina versiunii. |

Înainte de o actualizare pe Windows, închideți Loch, XTherion și orice compilare în curs: ThIDE nu
pornește programul de instalare cât timp rulează. Acesta înlocuiește dosarele `bin`, `lib` și `texmf`
ale Therion, așa că fișierele adăugate de dumneavoastră acolo se pierd; `therion.ini` se păstrează.
Dacă acest fișier încă setează `convert-path` sau `identify-path`, ștergeți acele linii, pentru că
Therion 6.4.1 și versiunile mai noi se opresc la ele.

Fiecare descărcare este verificată cu SHA-256 din listă (sau cu suma de control a GitHub) înainte de a
rula. **Revino** descarcă versiunea pe care o aveați înainte de ultima actualizare și o instalează din
nou; este disponibil de la Therion 6.4.0, prima versiune cu sumă de control pe GitHub.

### Legătura directă cu Mapiah

- **Leagă ThIDE și Mapiah (selecție și evidențieri în timp real)** (pornit implicit): **Editează cu
  Mapiah** pornește Mapiah legat de ThIDE, astfel încât selecțiile se urmăresc reciproc, iar Mapiah
  evidențiază modificările git, verificările stațiilor și diagnosticele. Necesită Mapiah 1.5.0 sau
  mai nou.
- **Un punct de stație ales în Mapiah:** *Arată definiția stației (.th)* (implicit) sau *Arată linia
  punctului în .th2*.

Vedeți [Legătura directă cu Mapiah](17-import-export-and-gis.md#legătura-directă-cu-mapiah).

### Actualizări Mapiah

ThIDE poate ține Mapiah la zi pentru dumneavoastră, fără să așteptați o versiune nouă de ThIDE.

- **Când Mapiah publică o versiune nouă:** *Nu face nimic*, *Doar anunță* sau *Oferă instalarea*
  (implicit). ThIDE contactează GitHub doar după ce sunteți de acord: la prima pornire, o notificare
  vă întreabă (**Verifică zilnic** / **Nu, mulțumesc**). După aceea verifică cel mult o dată pe zi.
  Nu trimite nimic despre dumneavoastră sau despre proiectele dumneavoastră.
- **Oferă doar versiuni testate cu ThIDE** (activat implicit): ThIDE citește o listă de
  compatibilitate păstrată în depozitul ThIDE, așa că versiunile noi de Mapiah sunt oferite după ce
  au fost verificate cu ThIDE. Când cea mai nouă versiune Mapiah nu este încă testată, este oferită
  cea mai nouă versiune testată.
- **Instalează … (netestat)** apare când cea mai nouă versiune Mapiah nu este încă testată. O
  instalează totuși, după un avertisment; notificarea despre versiunea nouă oferă același lucru.
  Faceți un commit sau o copie de siguranță a proiectului înainte de a edita schițe cu un Mapiah
  netestat.
- **Verifică acum**, **Actualizează la …**, **Revino la …** și **Pagina versiunii** fac ce spun. O
  notificare despre o versiune nouă oferă și **Săriți peste această versiune**.

Felul în care este actualizat Mapiah depinde de cum a fost instalat:

| Instalat ca | Ce face ThIDE |
|---|---|
| Nimic, vechea versiune de pe Flathub sau o copie instalată de dumneavoastră (Linux, macOS) | Instalează propria copie, doar pentru utilizatorul dumneavoastră (Linux: `~/.local/share/ThIDE/tools/mapiah`; macOS: `~/Library/Application Support/ThIDE/tools/mapiah`) și o folosește de acum înainte. Copia dumneavoastră rămâne neschimbată. |
| Flatpak-ul oficial (`org.mapiah.mapiah`) | Rulează `flatpak update`. |
| Windows | Rulează programul de instalare al Mapiah, care cere drepturi de administrator. |
| O cale setată în **Suprascriere** | Nimic: doar deschide pagina versiunii. Ștergeți suprascrierea ca ThIDE să poată gestiona Mapiah. |

Fiecare descărcare este verificată cu SHA-256 din lista de compatibilitate (sau cu suma de control
a GitHub) înainte de a instala ceva. ThIDE păstrează versiunea anterioară, așa că **Revino** se
întoarce la ea.

## Istoric local

Pornit sau oprit (implicit oprit) pentru toate proiectele și pentru cel deschis, cât timp se păstrează versiunile, cât spațiu pot ocupa, cel mai mare fișier păstrat,
spațiul ocupat și ștergerea istoricului local pentru acest proiect sau pentru toate. Versiunile sunt copii
complete ale fișierelor topografice, inclusiv coordonate, păstrate în afara proiectului, pe acest
calculator. Vedeți [Istoricul local](27-local-history.md#setări-și-ștergere).

## Asocieri de fișiere

Faceți ca tipurile de fișiere Therion să se deschidă în ThIDE (per utilizator, fără drepturi de
administrator). Fiecare rând afișează **Tip · Descriere · Stare**; **Asociază** / **Elimină** pentru
fiecare tip sau **Asociază toate**. Note specifice fiecărei platforme găsiți pe pagină și în
[docs/file-association.md](../../file-association.md).

## Extensii

Hook-uri pentru utilizatori avansați (toate dezactivate implicit; vedeți
[Extensibilitate](20-extensibility.md)):

- **Activează cârlige de script** — rulează o comandă **la deschidere / salvare / compilare** (folosiți
  `{file}` pentru cale).
- **Încarcă pluginuri** — reguli semantice personalizate (DLL-uri `ISemanticRule`) din subdosarul `plugins`
  al dosarului de setări ThIDE, încărcate la pornire.

### Server de unelte AI (MCP) — *experimental*

- **Activează serverul de unelte AI din aplicație (MCP)** — permite unui asistent AI local să acceseze
  proiectul deschis prin Model Context Protocol. Ascultă **doar pe 127.0.0.1** (loopback), pe un port
  aleatoriu, protejat de un bearer token; portul și tokenul sunt scrise în `mcp-endpoint.json`, în
  dosarul de setări al ThIDE. **Dezactivat implicit.** Vedeți
  [docs/mcp-host-setup.md](../../mcp-host-setup.md).
- **Urmează agentul (permite uneltelor AI să controleze fereastra)** — când este activat, asistentul poate
  deschide fișiere, muta focalizarea pe panouri, rula comenzi, salva și schimba aranjamentul. Când este dezactivat,
  poate în continuare să *citească* proiectul și să răspundă la întrebări, dar nu poate acționa asupra interfeței.
  Activat implicit (odată ce serverul însuși este activat).

### Panoul Asistent — *experimental*

Modelul local, compatibil OpenAI, cu care comunică [panoul Asistent](20-extensibility.md#asistenți-ai-mcp)
integrat (implicit LM Studio). **Panoul are nevoie și de serverul de unelte AI de mai sus** pentru a
accesa proiectul.

| Setare | Note |
|---|---|
| **Endpoint** | de exemplu `http://127.0.0.1:1234/v1`. |
| **Id model** | de exemplu `qwen3-coder-30b-a3b-instruct`. |
| **Buget de tururi de instrumente** | Câte schimburi cu instrumentele poate face o singură întrebare (1–50). |
| **Răspunde în limbaj natural după folosirea instrumentelor** | Împiedică modelul să vă returneze JSON brut. |
| **Produ întotdeauna un răspuns scris** | Sintetizează unul chiar și când modelul nu returnează niciunul. |
| **Transmite răspunsul cu un indicator de progres în timp real** | |
| **Cere modelului să pună sursa Therion propusă în blocuri de cod** | Vă oferă butoanele **Copiază / Inserează / Înlocuiește** pe bloc. |
| **Contextul spațiului de lucru** | Cât din rezumatul proiectului primește modelul la început: **Niciunul (doar unelte)** · **Fișă (rezumat compact)** · **Pachet (rezumat bogat)**. Cifrele sunt un instantaneu, așa că modelului i se cere să le verifice cu instrumentele. |
| **Adaugă pachetul de cunoștințe la instrucțiunile asistentului** | Activat implicit: cum funcționează proiectele Therion și ThIDE, apoi notele dumneavoastră (`assistant-skills.md`, lângă fișierul de setări) și cele ale proiectului (`assistant.md`, în dosarul de configurare al proiectului), câte 8 KB fiecare. |
| **Ce poate trimite asistentul modelului** | **Tot** (implicit; pentru un model care rulează pe acest calculator) · **Nu trimite modelului datele proiectului** (doar instrumente despre Therion și despre program, fără context, conversația nu se salvează) · **Ascunde valorile din rezultatele instrumentelor** (în măsura posibilului; răspunsurile devin mult mai slabe). Panoul întreabă o dată, înainte de prima întrebare. |

**CLI**-ul (`therion-cli`) și **LSP**-ul (`therion-lsp`) sunt executabile separate, nu setări de aici.

## Depanare

Comutatoare de nivel scăzut pentru **vizualizările web încorporate** ([vizualizatorul 3D](11-viewers.md#vizualizatorul-3d)
și graficele structurale). **Modificările intră în vigoare după repornirea ThIDE.** Aveți nevoie de
această secțiune doar dacă un panou web nu funcționează corect — vedeți
[Depanare și întrebări frecvente](22-troubleshooting-and-faq.md).

**Motor web încorporat (Linux / WebKitGTK):**

| Setare | Note |
|---|---|
| **Dezactivează redarea DMA-BUF** | Rezolvă un **panou web gol (alb/negru)** pe multe sisteme Linux (drivere NVIDIA, Wayland). Doar Linux; **activat implicit**. Ignorat dacă `WEBKIT_DISABLE_DMABUF_RENDERER` este deja setat în mediul dumneavoastră. |
| **Dezactivează compunerea accelerată (ultimă soluție)** | Forțează randarea software când panoul rămâne *în continuare* gol. **Dezactivează WebGL, deci vizualizatorul 3D nu mai poate randa** — este destinat graficelor structurale 2D. Doar Linux; dezactivat implicit. |
| **Vizualizare web offscreen (experimental)** | Randează conținutul web prin compozitorul aplicației, în loc să încorporeze o fereastră nativă. Poate rezolva probleme de încorporare, dar poate afecta gestionarea intrărilor de la tastatură și mouse. Doar Linux; dezactivat implicit. |

**Toate platformele:**

- **Activează instrumentele de dezvoltare web** — afișează butoanele **DevTools** și *Deschide o adresă
  web* în bara de instrumente a vizualizatorului 3D și permite inspectorul motorului prin clic dreapta ▸
  **Inspectează** / F12. Pentru dezvoltatori; dezactivat implicit.

## Scurtături tastatură

Reatribuiți orice comandă: faceți clic pe câmpul ei **Combinație** și apăsați combinația de taste (Esc
sau Delete o golește). Coloanele afișează **Comandă · Combinație · Implicit**; **Resetează** un rând sau
**Resetează tot la valorile implicite** (care listează scurtăturile modificate de dumneavoastră și cere
mai întâi confirmarea). Nimic nu se salvează până nu apăsați **OK** — **Renunță** readuce toate
combinațiile la starea anterioară. O combinație pe care o are deja altă comandă nu este preluată pe
tăcute: rândul afișează *Deja folosită de …* și vă oferă variantele **Înlocuiește** și
**Păstrează-o pe cea veche**. Comenzile livrate **fără** o combinație implicită sunt listate și ele aici,
deci aici le atribuiți. Valorile implicite curente sunt listate în
[Scurtături tastatură](21-keyboard-shortcuts.md).

---

Următorul: [Extensibilitate (CLI, LSP, pluginuri, hook-uri) →](20-extensibility.md)
