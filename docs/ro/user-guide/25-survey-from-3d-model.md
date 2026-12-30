# 25. O topografie derivată dintr-un model 3D

> [← Înapoi la Ghidul utilizatorului](README.md) · [Pagina proiectului ThIDE](../../../README.md)

O scanare laser sau un model fotogrammetric al unei peșteri are pereți, dar nu are topografie: nici
stații, nici vize, nici bucle de închis. **Derivă topografie din model 3D** așază o drumuire
Therion într-un asemenea model — un traseu principal, câte galerii laterale cereți, vize apropiate
de lungimea preferată care nu taie niciodată prin rocă, LRUD și radieri — și o scrie ca fișier `.th`
pe care îl puteți compila, desena și continua.

> **O topografie derivată nu este una măsurată.** Fiecare fișier scris începe cu un comentariu care
> spune asta, iar linia `instrument` spune că datele vin dintr-un model. Nu o trimiteți unui cadastru
> speologic drept topografie.

---

## Ce citește

| Format | Observații |
|---|---|
| **STL** (binar sau ASCII), **OBJ**, rețea **PLY** | Fișierul nu are unitate și nici „sus”: ThIDE ghicește (milimetri când modelul e uriaș, altfel metri, Z în sus) și vă spune — verificați. |
| **glb** (glTF binar) | Metri și Y în sus, după regulile formatului. Fișierele comprimate Draco nu sunt citite. |
| Nor de puncte **PLY**, **XYZ**, **PTS** | Doar puncte. Golurile dintre punctele scanate mai înguste de circa 0,4 m sunt închise (`void.holeClosing` într-un fișier de setări); dacă nu se găsește niciun spațiu închis, dați un punct de start în peșteră. |
| **LAS**, **LAZ** (LAS 1.0–1.4, comprimat sau nu) | Nor de puncte, ca mai sus. Datele waveform (forma de undă) din scanările lidar aeriene sunt lăsate deoparte, punctele sunt citite. Un LAZ scris de LASzip 1 (2011–2012) este refuzat: comprimați-l din nou cu un LASzip actual. Punctele clasificate drept zgomot și cele marcate ca reținute (withheld) sunt lăsate deoparte. Când sistemul de coordonate al fișierului spune unitatea (metri sau picioare), ea este folosită, nu ghicită, iar codul lui EPSG este scris la punctul fix. Z este în sus. |

Modelul trebuie să fie suprafața interioară a peșterii — o rețea închisă sau aproape închisă. Găurile
din scanare nu deranjează; cea mai mare gaură este luată drept intrare.

## Deschiderea

**Instrumente → Derivă topografie din model 3D…**, aceeași comandă din lista *Import* a barei de
instrumente, sau paleta de comenzi.

Fereastra are trei file: **Model**, **Setări** și **Ghid**.

## 1. Modelul

**Răsfoiește…** până la fișier, apoi verificați setările de **Intrare**: **Unități**, **Axa verticală** și
**Rotația nordului** (direcția busolei spre care arată axa +Y a modelului; 0 dacă +Y este nordul). Dacă
modelul este în coordonate reale de hartă, completați **Sistemul de coordonate** (de exemplu `UTM34N`) —
se scrie împreună cu punctul fix. Dacă le schimbați după aceea, apăsați din nou **Deschide**.

**Cum arată modelul** arată apoi dimensiunea în metri, dacă unitatea a fost ghicită, câte găuri are, câte
bucle are (când e închis) și câți voxeli și câtă memorie va cere pasul următor. Dacă dimensiunea pare
greșită, unitatea e greșită.

## 2. Setările

Porniți de la o **Presetare** și schimbați ce vă trebuie:

| Presetare | Pentru |
|---|---|
| **Schelet din scanare** (implicit) | Stații pe axa galeriilor, un inel de radieri, galerii laterale până când se văd 90 % din pereți. |
| **Doar traseul principal** | O singură linie de la start până la capătul cel mai îndepărtat. |
| **Traseul principal și galeriile mari** | Traseul principal și galeriile care pleacă din el, dacă au cel puțin 10 m lungime și 1 m lățime. |
| **Amănunțit** | Galerii pe orice nivel, nișe, 98 % din pereți, radieri adaptive. |
| **Topografie sintetică** | Ce ar fi adus o echipă: stații pe podea, un inel de radieri ca la DistoX, eroare de instrument adăugată. Util pentru teste și pentru învățat. |

**Vize** — **Lungimea preferată**, **Cea mai scurtă** și **Cea mai lungă**, și **Strategia**:

- *Aproape de lungimea preferată*: vize cât de aproape permite galeria;
- *Cât mai puține vize*: vize lungi;
- *Distanțe egale*: stații la distanțe egale;
- *La joncțiuni și coturi*: stații doar la joncțiuni, coturi, strâmtori și intrări în săli.

Oricare ar fi strategia, o viză nu are voie să treacă mai aproape de perete decât **Distanța față de
pereți**, să iasă din galeria lui sau să taie un colț prin rocă. Unde nimic nu se potrivește, limitele
sunt relaxate treptat, iar rezultatul spune unde. **Cea mai lungă verticală** limitează vizele în
puțuri (gol: un puț poate fi o singură viză).

**Drumul traseului principal** (la vize) — pe unde merge traseul principal de la punctul de start:

- *Automat*: prin punctele ghidului, dacă există, altfel până la capătul cel mai îndepărtat;
- *Până la capătul cel mai îndepărtat*, pe drumul cel mai scurt;
- *Până la capătul cu cel mai mare volum pe drum*;
- *Prin punctele ghidului*, în ordinea lor;
- *Până la capătul cel mai îndepărtat, ocolind strâmtorile*: același capăt, dar unde peștera are două drumuri
  îl alege pe cel mai larg, dacă nu e mult mai lung.

În linia de comandă: `--mainline auto|longest|largest|through-guide|roomiest`. În afară de prima și a patra,
nicio opțiune nu duce traseul principal prin punctele ghidului.

**Stații** — **Poziția stației**: pe axa galeriei, pe podea, pe tavan sau pe perete.

**Galerii laterale** — cât de mult se ramifică topografia din traseul principal:

- **Adâncime**: *Doar traseul principal*, *1 nivel* (galeriile din traseul principal), *2 niveluri*
  (și galeriile lor) sau *Nelimitat*;
- **Cea mai scurtă galerie** și **Cea mai îngustă galerie**: cele mai mici nu sunt topografiate;
- **Număr maxim de galerii** și **Buget de lungime**: limite ferme;
- **Bucle**: *Închide buclele*, *Închide buclele dacă e ieftin* (doar când merită, ca orice galerie) sau
  *Nu închide niciodată buclele*. O buclă mai scurtă de 20 m de jur împrejur (un bolovan, un stâlp) nu
  este topografiată (`--min-loop` în linia de comandă schimbă limita; 0 le topografiază pe toate);
- **Stații laterale în nișe**: o singură viză scurtă într-o nișă, mai ieftină decât o galerie.

**Acoperire** — **Ținta**: partea din pereți care trebuie să se vadă dintr-o stație. Galeriile se adaugă
una câte una, întâi cea care arată cel mai mult perete nou pe metru de topografie, până la țintă sau până
o oprește o limită. Nu se poate acoperi totul — ar trebui câte o galerie în fiecare fisură — așa că
buzunarele mai puțin adânci decât **Cel mai mic detaliu** nu contează, și nici suprafețele îngropate în
rocă, acolo unde două părți ale modelului se suprapun. La o peșteră reală mare așteptați-vă la 80–85 %,
nu la 100 %: restul sunt mai ales nișe și colțuri la câțiva metri de o stație. **Raza** este cât de departe
„vede” o stație (o distanță efectivă a radierilor).

**Radieri** — *Fără*, *LRUD (4 radieri)*, un *Inel* de-a curmezișul galeriei, o *Sferă*, *Adaptiv* (mai
multe radieri unde peretele e neregulat) sau *Uniform pe perete* (capetele răspândite uniform pe perete);
**Radieri pe stație**. **Inel perpendicular pe galerie** (bifat) așază inelul perpendicular pe axa galeriei;
debifat, inelul e perpendicular pe vize, care taie coturile, deci acolo e puțin oblic (`--ring-by-legs` în linia
de comandă).

**Gol și săli** — **Dimensiunea voxelului** (0 = automat: un sfert din lățimea minimă a unei galerii), **Lățimea minimă a
unei galerii** (legăturile mai înguste sunt tratate ca rocă — fiecare tăietură e raportată), **Cel mai
mic stâlp** (roca mai subțire din galerie, cum ar fi un om sau o coardă scanate, este ignorată) și ce se
face în **Săli mari**: *Nod (o stație centrală)*, *Pe axa lungă*, *Pe perimetru* sau *Păstrează
scheletul*.

**Citiri și rezultat** — **Numele stațiilor** (*Secvențial* 1, 2, 3 … sau *Pe ramuri*: un prefix de literă
pentru fiecare galerie), sub-topografii de o mărime dată, citiri carteziene în loc de ruletă/busolă/
clinometru și **eroare sintetică de instrument** (oprită implicit; fișierul spune când e pornită).

## 3. Ghidul — propriul punct de start și propriile vize

Totul este automat dacă nu spuneți altfel. În fila **Ghid** puteți:

- da un **Punct de start** (devine stația fixă) — debifați *Automat* și scrieți coordonatele;
- adăuga **Puncte** prin care trebuie să treacă traseul principal;
- adăuga **Vize** între puncte — câteva sau pe toate.

De îndată ce cele două puncte ale unei vize sunt valide, viza este **verificată pe model**: verde
când e liber, galben când trece prea aproape de un perete sau iese din intervalul de lungimi, roșu când
taie prin rocă (cu distanța până la impact și cât de multă rocă traversează) sau când un punct nu este în
galerie. **Înlănțuie punctele în vize** unește startul și punctele, în ordine. **Fixare** mută un
punct pe axa galeriei, pe podea, pe peretele cel mai apropiat sau (pentru un punct ales pe perete) în
galerie.

**Modul** spune ce se întâmplă cu restul: *Completează restul automat* (vizele voastre rămân cum
sunt, iar galeriile pe care le acoperă nu sunt topografiate din nou) sau *Doar vizele indicate*
(doar ale voastre, cu LRUD și radieri). **La viză blocată**: *Oprește cu eroare*, *Păstrează și
avertizează* sau *Omite*; **Forțează** pe o viză o păstrează orice ar spune verificarea (o coardă
scanată poate arăta ca roca).

Punctele pot fi date în *Coordonatele modelului* (metri, Z în sus, nordul aplicat — ce folosește
rezultatul) sau în *Coordonatele fișierului* (cum arată fișierul în alt program) — **Coordonate**.
**Încarcă ghid…** citește un ghid salvat înainte, o drumuire Therion cu un `fix` în coordonatele
modelului sau o topografie `.lox` / `.3d` — ultima vă dă radieri și LRUD din scanare pentru o topografie
pe care o aveți deja.

### Indicarea pe model

În loc să scrieți coordonatele, le puteți alege cu un clic pe model. **Arată modelul în Vizualizatorul
3D** arată modelul singur în Vizualizatorul 3D; **Alege puncte în Vizualizatorul 3D** pornește alegerea
(și arată modelul dacă vizualizatorul arată altceva). Apoi:

- un **clic pe pereți** adaugă acolo un punct, unit printr-o viză cu punctul dinainte (debifați *Unește
  fiecare punct ales cu cel dinainte* ca să puneți doar puncte); rotirea modelului nu adaugă niciunul și
  nici un clic în gol;
- **butonul cu țintă** de lângă un punct — sau lângă punctul de start — mută acel punct la următorul clic;
- punctele ghidului sunt **marcate** pe model, punctul de start cu verde.

Un punct ales stă pe perete, de aceea **Fixarea** lui devine *Suprafață*: este mutat chiar în interiorul
galeriei, iar vizele lui sunt verificate de acolo. Schimbați fixarea unui punct în *Podea* sau *Axă* dacă
preferați. Un clic pe exteriorul tavanului (privind din afara peșterii) dă un punct sub tavan; pentru
podea priviți dinăuntru sau de dedesubt.

Un **nor de puncte** nu are o suprafață pe care să dați clic: este arătat prin suprafața golului său —
blocuri de voxeli — care se construiește întâi (cu bara de progres a rulării; o rulare ulterioară o
refolosește). Un gol mare este arătat cu blocuri mai mari.

## 4. Rulare, verificare, salvare

**Rulează** construiește golul și scheletul modelului (partea lentă — de la secunde la minute; este
refolosită cât timp schimbați doar setările de vize, galerii, acoperire și radieri) și așază
topografia. **Rezultat** arată stațiile, vizele și lungimea, galeriile și buclele, lungimile
vizelor, acoperirea atinsă și de ce s-a oprit, radierile și tot ce e blocat, prea aproape de pereți
sau relaxat. O legătură între două galerii care are în ea un perete prea subțire pentru voxeli este
lăsată deoparte. O viză rămâne blocată doar unde nu s-a găsit altă legătură cu o parte a peșterii;
rezultatul le numără: verificați-le pe model.

**Previzualizare 3D** arată modelul cu topografia derivată în vizualizatorul 3D. **Salvează .th…** scrie
topografia și, lângă ea, `<nume>.mesh-survey.json` cu toate setările și constatările; *Scrie și
straturile de depanare* adaugă scheletul și zonele pe care nu le vede nicio stație ca fișiere `.ply`,
plus o previzualizare `.lox`.

## Din linia de comandă și dintr-un asistent

`therion-cli mesh-survey inspect|check-leg|run <model>` face același lucru fără interfață; rulat fără
argumente, arată opțiunile. Instrumentele MCP `mesh_survey_inspect`, `mesh_survey_check_leg` și
`mesh_survey_run` îi dau unui asistent același lucru și întorc doar numere (vezi
[configurarea gazdei MCP](../../mcp-host-setup.md)).

## Bine de știut

- Datele reale rămân pe calculatorul vostru: nu se trimite nimic nicăieri.
- Un model în unitatea greșită dă dimensiuni absurde în fila Model; corectați unitatea înainte de rulare.
  Un model trecut prin alt program poate să fi fost redimensionat: comparați dimensiunea lui cu a peșterii
  (un model de zece ori prea mare e în decimetri). Dacă fila Model spune că modelul e mult mai înalt
  decât lat, încercați Y ca axă în sus. Un model mai înalt decât orice peșteră cunoscută primește un
  avertisment care numește o unitate mai probabilă.
- Unitatea greșită face rularea lentă și rezultatul greșit: setările în metri (lungimea vizelor,
  mărimea sălilor, raza acoperirii) se aplică atunci unei peșteri de zece ori mai mari, deci ies de zece
  ori mai multe vize, iar galeriile obișnuite sunt luate drept săli.
- Scanările mari cer memorie: fila Model spune cât. O rulare rămâne sub 30 de milioane de voxeli (circa
  4 GB): o peșteră care cere mai mult primește voxeli mai mari. Ca să ceară mai puțin, măriți dimensiunea
  voxelului (sau lățimea minimă a unei galerii).
- Dintr-un nor de puncte se păstrează câte un punct la fiecare cub de 2 cm (**Distanța între puncte** în
  fila Model, gol le păstrează pe toate; `--point-spacing` în linia de comandă), așa că încape și o scanare de sute de
  milioane de puncte. Când lasă puncte deoparte, fila Model spune câte a păstrat. Un LAZ comprimat este
  decomprimat pe toate nucleele procesorului deodată.
- Un punct LAS/LAZ pe care fișierul îl clasifică drept zgomot sau îl marchează „withheld” (reținut) este
  lăsat deoparte: zgomotul vine de obicei din praf, picături de apă sau oameni și, păstrat, pune rocă în
  aer. Bifați **Păstrează zgomotul** sau **Păstrează punctele reținute** în fila Model (`--keep-noise`,
  `--keep-withheld`) când clasificarea este greșită.
- Fișierul derivat este un punct de plecare. Redenumiți stațiile, adăugați `team` și date, și păstrați-i
  antetul.
