# Numeriksen Windows-sovelluksen uusi ilme

Toteutussuunnitelma uuteen chattiin, 4.12.2026. Projektin juuri on `C:\Dev\Numeris`. Suunnitelma koskee natiivia WinUI 3 -työpöytäsovellusta. Käyttöliittymän kieli on edelleen englanti. Raportoi käyttäjälle suomeksi.

## 1. Omistajan hyväksymä tavoite

Tee Numeriksesta viitekuvien mukainen lämmin, tumma analytiikkasovellus. Etusivulla käyttäjän silmä löytää ensin kävijäluvun, sitten kehityksen ja lopuksi huomiota vaativat kohteet. Käytä kapeaa, vahvaa otsikkokirjainta, mattapintoja, luonnonvalkoisia valintoja ja yhtä säästeliäästi käytettyä korallikorostusta. Käytä kaikilla sivuilla luonnollista kirjoitusasua, esimerkiksi **Overview**, **Google Search**, **Sitemap URLs**, **Sources**, **Visitors**, **Needs attention**. Käyttäjä korjasi tämän erikseen. Säilytä lyhenteiden ja tuotenimien oikea kirjoitusasu, esimerkiksi URL, URLs, API, Bing ja PageSpeed.

Kolme sivua määrittävät asettelun ja kaksi lähikuvaa kaavioiden esitystavan. Sovella yhteistä ilmettä myös muille Windows-sivuille niiden nykyisillä rakenteilla. Numeriksen nykyinen sisältö, toiminnallisuus, saavutettavuus ja datan merkitys kuuluvat toteutukseen. Kuvien luvut, päivämäärät, kellonajat, yhteystilat ja sivustot ovat esimerkkejä. Tuotantoon lähdearvot tulevat nykyisistä sidonnoista.

## 2. Avaa nämä viisi kuvaa ennen toteutusta

Kuvat on tallennettu tämän tiedoston viereiseen `references`-hakemistoon. Ne kulkevat suunnitelman mukana. Toteutuksessa niitä käytetään silmämääräiseen vertailuun. Sovellus piirtää kontrollit, tekstin ja kaaviot natiivisti.

| Kuva | Käytä mallina | Ratkaisu kuvien välisiin eroihin |
|---|---|---|
| [Overview](references/overview.png) | Otsikkorivi, leveä kävijäkortti, tunnuslukujen oikea sarake, Needs attention omalla rivillään, Sites-taulukko | Kaavion viiva ja viimeisin piste määräytyvät viivakaavion lähikuvasta. Säilytä kuvasta puuttuvat nykyiset sarakkeet ja toiminnot. |
| [Google Search, korjattu kirjoitusasu](references/google-search-indexing.png) | Valittu Indexing-välilehti, kolmen luvun yhteenveto ja ilmava URL-taulukko | Tämä on hyväksytty versio. Mallinna muidenkin sivujen otsikoiden kirjaintapa tästä kuvasta. |
| [Sources](references/sources.png) | Auki oleva Cloudflare, syötekenttien rajaus, vaalea Save, hillitty Test ja supistetut palveluntarjoajat | Kuvan isoin kirjaimin kirjoitettu pääotsikko toteutetaan muodossa **Sources**. Pidä Sources nykyisellä paikallaan navigaatiossa. |
| [Visitors, viivakaavio](references/visitors-line.png) | Nykyjakson vaalea viiva, edellisjakson lämminharmaa katkoviiva, viimeisen mittauksen avoin korallirengas ja arvo | Lähikuva Overview-kortin graafisesta osuudesta. Jakson nimi seuraa todellista valintaa. |
| [Visitors, pylväskaavio](references/visitors-columns.png) | Seitsemän päivän mattapylväät, arvot pylväiden yläpuolella, viimeisin mittaus korallilla | Lähikuva ensisijaisesta määräsarjasta. Säilytä oikean Traffic-raportin Pageviews-rinnakkaissarja. |

Alkuperäisten puhelinkuvien tyyli löytyy samalta koneelta polusta `C:\Users\EmmaH\Downloads\`. Tiedostot ovat `Screenshot_20261204-114448.png` (etusivu), `Screenshot_20261204-114456.png` (valittu segmentti ja rengas), `Screenshot_20261204-114509.png` (rivijako) ja `Screenshot_20261204-114522.png` (lomake). Viisi yllä olevaa Windows-kuvaa riittävät toteutuksen päävertailuun.

## 3. Ennen ensimmäistä muutosta

1. Lue projektin ajantasainen `AGENTS.md`. Tarkista nykyinen haara ja `git status --short --branch`. Suunnitelmaa kirjoitettaessa haara oli `codex/numeris-report-fixes`. Työpuussa oli laajoja paikallisia muutoksia, mm. Overview-, Sources-, Apps-, AI- ja testitiedostoissa. Tarkista koskettamiesi tiedostojen nykyinen sisältö ja diffi. Rakenna muutos niiden päälle. Noudata projektin haarasääntöä. Commit, push ja PR jäävät tämän toimeksiannon ulkopuolelle.
2. Tarkista `Numeris/Numeris.csproj`, `Numeris/Themes/Tokens.xaml`, `Numeris/MainWindow.xaml`, `Numeris/Themes/ChartTheme.cs`, `Numeris/Themes/ChartPalette.cs` ja `TESTING_AND_MAINTAINABILITY.md`. Tarkistushetkellä käytössä olivat Windows App SDK 2.6.4 ja LiveChartsCore.SkiaSharpView.WinUI 2.0.5. Käytä projektin olemassa olevia versioita.
3. Etsi vanhaan palettiin sidotut käyttöpaikat ja testit. Tarkista etenkin `NumerisAccentBrush`, `ChartPalette.Accent`, `HeroValueTextStyle`, `PeriodSelector`, `StatusPill` ja `NumerisLogo`. Sama oranssi on palvellut brändiä, toimintoa ja kaaviosarjaa. Ratkaise kunkin käyttökohdan rooli ennen resurssiarvon vaihtamista.
4. Käytä ulkoasun todentamiseen eristettyä WinUI-testiajoa ja synteettistä testidataa. Tämä työ ei tarvitse henkilökohtaista analytiikkaa, oikeita avaimia, ulkoista synkronointia tai Numeris MCP -lukua. Säilytä asennetun sovelluksen asetukset ja tietokanta.

## 4. Vaihe A – yhteiset värit, fontit ja mitoitus

Tee muutos ensin `Numeris/Themes/Tokens.xaml`-tiedostossa. Käytä olemassa olevia resurssiavaimia silloin, kun niiden merkitys pysyy samana. Erota omaksi resurssikseen vain rooli, joka tarvitsee eri arvon. Alla olevat värit pohjautuvat viitesovelluksen paikalliseen `InShapeColors.kt`-tiedostoon. Kaaviopalkin neutraali väri ja työpöydän koot ovat tämän suunnitelman lähtöarvoja. Tarkista ne lopuksi oikeassa WinUI-ikkunassa.

| Käyttökohde | Lähtöarvo | Käyttösääntö |
|---|---|---|
| Sovelluksen tausta | `#151412` | Sama lämmin musta otsikkorivin, navigaation ja sisältöalueen alla. Shellin nykyinen Mica ja natiivit ikkunatoiminnot säilyvät. |
| Kortti ja kontrollipinta | `#242321`, `#2B2A27` | Mattapinnat. Valittu sivupalkin rivi erottuu hienovaraisesti taustasta. |
| Kortin reuna ja jakoviiva | `#42403C` | Ohut, yleensä 1 DIP. Syötekentän tunnistettava reuna voi käyttää vaaleampaa `#88837B`-sävyä. |
| Pääteksti ja valitun kontrollin täyttö | `#F3F0E9` | Tummalle pinnalle luonnonvalkoinen teksti. Vaalean valinnan tai Save-painikkeen teksti `#151412`. |
| Toissijainen teksti | `#BEBAB2`, hiljaisempi `#A49F97` | Selitteet, päivämäärät, akselit ja päivitysaika. Tarkista kontrasti myös kortin päällä. |
| Korostus | `#FF7064` | Viimeisin mittaus ja huomiota tarvitseva tila. Onnistuneen vertailun oletusesitys on etumerkki ja luettava teksti. Säilytä virheiden, varoitusten ja onnistumisten erottelu myös sanallisesti. |
| Kaavion pylväät | noin `#BEBAB2` ensisijaiselle sarjalle | Toissijaiselle sarjalle erottuva tummempi neutraali. Tarkista vierekkäisten sarjojen ero aidolla korttipinnalla. |
| Numeriksen logo | Nykyinen brändioranssi `#F56E0F` | Käytä nykyistä vektorilogoa, sen kaikkia osia ja olemassa olevaa animaatiota. Erota logo toimintojen väristä mahdollisen yhteisen resurssin kohdalla. |

**Typografia.** Viitesovelluksen `C:\Dev\InShape\app\src\main\java\com\emmah\inshape\ui\theme\Type.kt` käyttää otsikoissa **Antonia** ja perustekstissä **Interiä**. Käytä näitä myös Numeriksen sisällössä. Paikalliset lähteet ovat `C:\Dev\InShape\app\src\main\res\font\anton_regular.ttf` ja `inter.ttf`. Niiden mukana olevat lisenssit löytyvät poluista `app/src/main/assets/OFL-Anton.txt` ja `docs/redesign-monochrome/OFL-Inter.txt` kyseisessä projektissa. Tarkista fonttien sisäinen perhenimi ja lisenssit, lisää käytetyt fontit ja niiden lisenssit Numeriksen omiksi sisältötiedostoiksi. Ajon tulee toimia ilman koneelle erikseen asennettuja fontteja tai viittauksia toiseen repoon. Tarkista myös Skialla piirrettyjen kaavioiden numerot ja kirjaimet. Järjestelmäikonit säilyttävät oman kuvakefonttinsa.

| Tekstirooli | Leveän työpöytäikkunan tavoite, DIP |
|---|---|
| Sivun pääotsikko | Anton 44–52, otsikoissa tavallinen kirjoitusasu. Tiiviissä asettelussa aloita koosta 36. |
| Osion otsikko | Anton 25–30. Kortin sisäisessä alaotsikossa 20–24. |
| Hero-arvo / tavallinen tunnusluku | Anton 56–68 / 32–40. Sovita myös pitkä paikallisesti muotoiltu luku. |
| Leipäteksti, nav, kentät ja taulukot | Inter 14–16. Käytä korostukseen 600-painoa. Numeroille tasaleveät numeromerkit fontin tuen mukaan ja taulukoissa oikea tasaus. |
| Akselit, selitteet ja metatiedot | Inter 12–14. Pidä taustasta erottuva kontrasti ja tilaa pitkille päivämäärille. |

Määritä mitat yhteisiin tyyleihin. Aloita korteissa 12–16 DIP:n pyöristyksellä, 20–24 DIP:n sisämarginaalilla ja osioiden välissä 24 DIP:llä. Hyödynnä nykyistä 8 pisteen välistysjärjestelmää. Tarkista Antonin g-, p- ja y-kirjainten alapidennykset sekä isoja lukuja sisältävät rivit. Käyttäjä välttää piste- ja pallomerkkejä sanojen erottimina sekä värillisiä pystyraitoja korttien vasemmalla reunalla.

## 5. Vaihe B – sovelluskehys ja yhteiset kontrollit

1. Säilytä `MainWindow.xaml`-tiedoston oma otsikkorivi, ikkunan vetäminen ja suurennus-/sulkemispainikkeet. Säilytä nykyinen `NavigationView`, kohteiden järjestys, Apps-kohde ja käytössä olevat kuvakeassetit. Valitulla rivillä lämmin hiilenharmaa pinta ja luonnonvalkoinen teksti. Rajaa toiminnon vaalea täyttö ensisijaiseen toimintoon sekä valittuun raportin välilehteen tai jaksoon.
2. Muotoile `PeriodSelector` ja raporttien nykyinen `SelectorBar` viitekuvan segmenttien tapaan. Säilytä jaksojen **7 days**, **30 days**, **90 days** ja **All** arvot ja näppäimistökäyttö. Konseptin pudotusvalikon ja päivämääräpainikkeen tehtävä on osoittaa valitun jakson sijainti. Käytä jo toimivaa jaksovalintaa. Refresh säilyttää nimensä ruudunlukijalle, busy-tilansa ja nykyisen komentonsa.
3. Päivitä `CardHeader`, `KpiCard`, `DeltaBadge`, `StatusPill`, `Sparkline` ja `HorizontalBars` siltä osin kuin ne käyttävät vanhaa väriä tai tekstihierarkiaa. Säilytä tyhjät arvot, tilatekstit ja muutoksen suunta. Sivustotaulukon pienet trendit saavat jäädä pelkistetyiksi. Kortit ja tilat eivät tarvitse koristelua tietojen lisäksi.
4. Tarkista painikkeen perus-, hover-, painettu, valittu, pois käytöstä ja näppäimistöfokus. Testaa erityisesti vaalean Save-painikkeen tumma teksti sekä tumman Test-painikkeen reuna. Säilytä nykyinen poistotoimintojen vaaratyyli ja rivikohtaisen poistopainikkeen saavutettava nimi.

## 6. Vaihe C – kolme vertailusivua

### Overview

Työtiedostot ovat `Numeris/Views/DashboardPage.xaml`, tarvittaessa sen code-behind ja `Numeris/ViewModels/DashboardViewModel.cs`. Vertaa kuvan koko sivua sekä erikseen kävijäkaavion lähikuvaa.

1. Pidä yläotsikko omalla taustattomalla alueellaan. Näytä **Overview** ja suhteellinen päivitysaika vasemmalla. Kokoa nykyiset domain-, jakso-, refresh- ja AI chat -toiminnot samaan headeriin. Kapealla leveydellä kontrollit saavat siirtyä seuraavalle riville.
2. Käytä koko sisältöleveyden `TrafficHeroCard`-korttia. Leveässä ikkunassa vasemmalla kävijäotsikko, pääarvo ja kelvollinen muutos, keskellä vertailukaavio ja oikealla hakuklikkaukset, indeksointi ja uptime kolmena avarana rivinä. Pääarvolla ja kaaviolla on yhteinen aikaväli. Säilytä nykyiset tunnuslukujen merkitykset, kattavuustekstit ja jakaumat. Jos leveys loppuu, siirrä kaavio luvun alle ja KPI:t omalle riville tai allekkain. Tarkista erityisesti nykyiset `WideLayout`- ja `NarrowLayout`-setterit ja niiden grid-sarakkeet.
3. Aseta **Needs attention** heti kävijäkortin alle myös leveässä ikkunassa. Käytä nykyistä havaintotekstiä, vakavuutta ja kohdetta. Säilytä rivin navigointi oikealle välilehdelle ja nykyinen selitystoiminto. Näytä tyhjän listan todellinen tila.
4. **Sites** saa rauhallisen otsikkorivin, vasemmalle sivustonimen ja oikealle numerot. Säilytä kaikki nykyiset sarakkeet ja rivin domain-rajaus, vaikka kuvassa näkyy neljä saraketta. Säilytä myös muut nykyiset raporttiosiot, **Top pages**, sivun tietopaneeli, AI-paneeli sekä ensikäynnistyksen näkymä. Sommittele lisäsisältö vertailukuvan näkyvän osan jatkoksi.

### Google Search ja Indexing

Työtiedostot ovat `Numeris/Views/SearchConsolePage.xaml`, `Numeris/ViewModels/SearchConsoleViewModel.cs` ja olemassa oleva `SitemapUrl` tiedostossa `Numeris/Models/AnalyticsRows.cs`.

1. Sivun otsikko on **Google Search** ja Indexing-sisällön otsikko on **Sitemap URLs**. Välilehdet pysyvät järjestyksessä Overview, Queries, Pages, Devices, Indexing. Aktiivinen välilehti erottuu vaalealla täytöllä ja tummalla tekstillä.
2. Toteuta yksi kolmen tunnusluvun yhteenvetopinta. Käytä `BuildIndexing`-metodin saman latauksen aktiivisia rivejä, joilla `RemovedAt is null`. **URLs inspected** laskee `HasInspectionData`-rivit. **Indexed** laskee tarkastetut `IsIndexed`-rivit. **Not indexed** laskee tarkastetut rivit, joilla `IsIndexed` on epätosi. Esimerkiksi 10 indeksoitua, 2 tarkastettua indeksoimatonta ja 3 tarkastamatonta tuottaa 12 / 10 / 2. Säilytä erilliset no sitemap data- ja not inspected yet -tilat sekä käynnissä olevan tarkastuksen eteneminen ja virheilmoitukset.
3. Näytä rivillä polku, indeksointitila ja **Last inspected**. Käytä jo olemassa olevaa `LastInspectedAt`-arvoa ja yhteistä päivämäärämuotoilua. Pidä nykyinen **Coverage**-tieto luettavissa esimerkiksi omassa sarakkeessaan tai rivin toisella tekstirivillä. Täysi URL säilyy työkaluvihjeessä. Tarkastamattoman rivin tilaan kuuluu nykyinen neutraali puuttuvan tiedon esitys. Korosta tekstillä ja harkitusti korallilla nimenomaan vahvistettu **Not indexed**.
4. Säilytä oikean yläkulman refresh, sen nykyinen URL Inspection -polku ja rinnakkaisajon esto. Sivun avaaminen tai välilehden tyylin vaihtuminen ei itsessään tee verkkokutsua.

### Sources

Työtiedostot ovat `Numeris/Views/SourcesPage.xaml`, sen olemassa olevat osat ja `Numeris/ViewModels/Sources/`. Kytke visuaalinen työ nykyisiin kontrolleihin, tapahtumiin ja sidontoihin.

1. Toteuta pääotsikko **Sources**. Cloudflare, Google ja Bing toimivat nykyisinä avattavina palveluntarjoajakortteina. Käytä koko otsikkoriviä avaamiseen, pidä chevron oikeassa reunassa ja tee avautumistila näkyväksi myös näppäimistöllä. Kuvan Cloudflare on avattu vertailukuvaa varten.
2. Cloudflaren sisällä näytä ensin tallennetut kohteet, sitten nykyinen lisäyslomake. Käytä Domain- ja Zone ID -kenttiä rinnakkain kun tilaa on, API token seuraavalla rivillä. Vaalea **Save**, reunallinen **Test**. Pidä Cloudflare Web Analytics, Google-palvelut, Bing, mobiiliraportoinnin asetukset ja Android-siirron nykyiset toiminnot saavutettavissa.
3. Piirrä kenttäotsikot oikeina WinUI-kenttien otsikoina tai saavutettavina niminä. Säilytä PasswordBox, salaisuuksien käsittely, validoitavat syötteet, InfoBar-palautteet sekä lähdekohtainen busy-tila. Käytä lomakkeen tarkistukseen synteettisiä paikallisia arvoja. Sourcesin tehtävä on asetusten hallinta. Raportin päivitys kuuluu jatkossakin raporttisivulle.

## 7. Vaihe D – kaaviot ja datan rehellisyys

Kaavioiden yhteiset omistajat ovat `Numeris/Themes/ChartTheme.cs`, `ChartPalette.cs`, `ChartLegend.cs`, `ChartTooltip.cs` ja `Tokens.xaml`. Sarjat muodostetaan nykyisissä ViewModeleissa. Pidä kaavioiden luonti ja tyhjät tilat nykyisellä `AttachChart` / `ApplyData` -polulla.

**Overview-kävijäviiva.** Nykyinen `DashboardViewModel` tekee vertailusarjan `CreateComparisonLineSeries`-kutsulla ja kävijät `CreateLineSeries`-kutsulla oranssina aluetäyttönä. Piirrä nykysarja noin 2–3 DIP:n luonnonvalkoisella viivalla ilman täyttöä. Säilytä suorat viivasegmentit. Piirrä edellisjakso ensin, noin 1,5–2 DIP:n lämpimänharmaana katkoviivana. Selitteen viivanäytteet vastaavat oikeita sarjoja. Säilytä nykyinen edellisjakson päivien kohdistus.

Lisää viimeisimpään mitattuun pisteeseen noin 8 DIP:n avoin korallirengas. Käytä `DateSeries.LatestIndex`-tulosta ja näytä arvo pisteen yläpuolella, kun se mahtuu. Varaa oikeaan ja yläreunaan tilaa tai siirrä selitettä sisäänpäin. Käytä nykyisen LiveCharts-version tukemaa pisteen tyylitystä tai annotaatiota. Koriste ei muodosta omaa seliteriviä, toista arvoa tooltipissa tai muuta asteikkoa. Koko sarjan ollessa tyhjä ei synny viimeistä pistettä. Harvojen havaintojen nykyiset näkyvät pistemerkit säilyvät.

**Cloudflare Traffic.** `CloudflareViewModel` muodostaa `Visitors`- ja `Pageviews`-sarjat nykyisin samalla päiväkohdistuksella. Käytä seitsemän päivän näkymässä tasapohjaisia mattapylväitä ja lievästi pyöristettyjä yläkulmia. Asteikko alkaa nollasta. Ensisijainen sarja on vaalea, rinnakkaissarja hillitympi ja vain viimeisin mitattu ensisijainen pylväs koralli. Käytä nykyistä `CreateMatteColumnSeries`-korostusta ja sen `highlightIndex`-parametria. Älä kasaa Visitors- ja Pageviews-sarjoja päällekkäin, koska ne eivät ole yhteenlaskettavia.

Näytä lyhyen jakson ensisijaisen sarjan arvot pylväiden yläpuolella, kun arvot ja pylväät mahtuvat erottumaan. Oikeassa kahden sarjan kortissa voi priorisoida Visitors-tekstit ja näyttää molemmat arvot yhteisessä tooltipissa. Kapeassa tilassa harvenna tai piilota arvotekstit ennen kuin ne osuvat toisiinsa. Säilytä nykyinen `ChartDenseSeriesThreshold` (nyt 14) ja pitkien jaksojen viivaesitys. Konseptin seitsemän lukua sopivat tarvittaessa synteettiseen vertailuun: 500, 610, 580, 750, 690, 810 ja 880.

**Yhteiset säännöt.** Vaaka-apuviivat ovat ohuita ja vaimeita. Käytä päivämerkintöjen nykyistä leveysperusteista harvennusta ja `DisplayFormat`-muotoilua. Kulloinenkin yksikkö ja mahdollinen toinen Y-akseli säilyvät. Monisarjaisessa raportissa sarjat pitää voida tunnistaa selitteestä myös ilman korallia. Päiväkohtainen puuttuva havainto jättää todellisen aukon, mitattu nolla on arvo. Päivitetyn sovelluksen on kestettävä myös ensimmäinen havainto, katkos keskellä jaksoa, puuttuvat loppupäivät, pelkät nollat ja koko jakson tyhjä aineisto. `PeriodComparison` päättää edelleen, milloin prosenttimuutos voidaan näyttää. Kaavioiden kuvissa näkyvä viikkosumma ei muuta tuotannon laskentaa.

## 8. Vaihe E – sovita yhteinen ilme muuhun tuotteeseen

Käy läpi Cloudflaren muut välilehdet, Google Searchin muut välilehdet, Bing, Performance, Health, Apps sekä Overview’n sivupaneelit ja Sourcesin dialogit. Korjaa vain näkyvät ristiriidat uusien yhteisten tyylien kanssa, kuten vanhaan oranssiin jäänyt oletustoiminto, leikkautunut otsikko tai erottumattomat kaaviosarjat. Säilytä provider-kohtaiset mittarit, raporttien omat yksiköt, automaationimet, navigointi ja nykyiset tyhjät tilat. Älä laajenna työtä Android-sovellukseen, tietokannan skeemaan tai analytiikkapalveluihin.

Päivitä toteutuksen lopuksi vain muuttuneet visuaaliset sopimukset projektin aktiivisissa ohjeissa ja testeissä. Erityisesti `AGENTS.md` nimeää nyt vanhat palettiarvot, oranssin segmenttivalinnan ja kaaviotyylit. Säilytä samassa tiedostossa oleva muu käyttäjän työ. Älä palauta työpuusta aiemmin poistettuja suunnitelmia.

## 9. Todennus ja valmistumiskriteerit

Aja komennot projektin juuresta Windowsissa. Kyseessä on suoritettava konsolitestiohjelma. Tarkista prosessin paluukoodi ja sen tulostamat oikeasti ajetut tapaukset.

```powershell
dotnet build Numeris.slnx -c Debug -p:Platform=x64
dotnet run --project Numeris.Tests/Numeris.Tests.csproj -c Debug -p:Platform=x64
dotnet run --project Numeris.Tests/Numeris.Tests.csproj -c Debug -p:Platform=x64 -- --charts-ui
dotnet run --project Numeris.Tests/Numeris.Tests.csproj -c Debug -p:Platform=x64 -- --ui-coverage
```

Tarvittaessa anna kummallekin UI-ajolle sen tukema valinnainen synteettisten kuvien kohdehakemisto jo ensimmäisellä ajolla. Käytä erillisiä tämän työn omia paikkoja projektin `reports/`-hakemistossa. `ChartUiRegressionTests` tarkistaa jo 1440 ja 900 pikselin levyisiä ikkunoita, jaksoja, null-arvoja, nollia, kaaviotyyppejä ja tooltipia. `NativeUiRegressionTests` kattaa useiden sivujen latausta. Tarkista ajon todellinen kattavuus ja täydennä puuttuvat kuvat oikeista näkymistä. Tavallinen `dotnet test` ilman suoritettuja tapauksia ei todenna näitä.

| Tarkistus | Hyväksyttävä havainto |
|---|---|
| Viisi kuvavertailua | Todellisesta WinUI-ikkunasta nähdään Overview, Google Searchin Indexing, Sources avattuna Cloudflareen, kävijäviiva ja Traffic-pylväät. Vertaa tässä tiedostossa linkitettyihin kuviin. Vertaa hierarkiaa, värirooleja, kirjainmuotoja ja asettelua. Testidatan arvot saavat poiketa. |
| Ikkuna ja teksti | Tarkista ainakin 1440 ja 900 pikselin ikkuna ja kirjaa käytetty DPI. Kokeile lisäksi suurennettua Windows-tekstiä. Otsikot, päivämerkinnät, KPI:t, painikkeet ja kenttien otsikot pysyvät luettavina. Tarvittaessa käytetään pystysuuntaista asettelua tai taulukon paikallista vieritystä. |
| Kirjoitusasu ja fontit | **Google Search**, **Sitemap URLs** ja **Sources** näkyvät näissä muodoissa myös ajossa. Antonin kirjainmuodot näkyvät otsikoissa. Kontrollien ja listojen pienet tekstit ovat luettavia. Tarkista, että fonttitiedostot ovat rakennuksen tulosteessa ja sovellus lataa ne omista resursseistaan. |
| Indeksoinnin laskenta | Testaa täydellinen tarkastus, osittainen tarkastus, tarkastamaton sivu sekä poistettu URL. Tarkista samalla Last inspected, Coverage, virheviesti ja tyhjä tila. Lisää kohdennettu laskentatesti, jos kolmen luvun uusi esitys jää kattamatta nykyisissä testeissä. |
| Kaavioiden käyttäytyminen | Täydellä viikolla oikeat seitsemän päivää. Puuttuvan viimeisen päivän kohdalla korostus edellisessä toteutuneessa mittauksessa. Nolla säilyy. Vertailuviiva pysyy katkoviivana. 30 päivän Traffic siirtyy viivaan. Yksiköt ja molemmat Traffic-sarjat ovat luettavissa. Tarkista tooltip, selite ja skaalauksen vaikutus arvolappuihin. |
| Toiminnot | Tab-fokus näkyy tummalla ja vaalealla pinnalla. Jakso ja domain vaihtuvat, sivustorivi rajaa ja palauttaa, huomiorivi avaa oikean raporttivälilehden, Esc sulkee paneelin. Sourcesin kentät ja painikkeet toimivat eristetyssä testissä. Tarkista myös palaute toiminnon aikana ja käytöstä poistetun painikkeen erottuvuus. |
| Saavutettavuus | Tarkista tavallisen tekstin vähintään 4,5:1 ja suuren tekstin vähintään 3:1 kontrasti. Varmista tilateksti ja näkyvä fokus, erotettavat interaktiivisten kontrollien reunat ja toimiva Windowsin suuren kontrastin tila. Käytä järjestelmän kontrastivärejä siellä, missä omat täytöt peittäisivät fokuksen tai valinnan. |

Jos nykyinen testi lukitsee tarkoituksella muuttuvan värin tai vanhan asettelun, vaihda vain kyseinen odotus uuteen hyväksyttyyn sopimukseen. Säilytä datan, navigoinnin ja saavutettavuuden käyttäytymistarkistukset. Aja muutetut tarkistukset uudelleen. Kirjaa erikseen todelliset ajot, silmämääräiset tarkistukset ja mahdolliset ympäristön estämät tapaukset.

Työ on valmis, kun kaikki viisi vertailukohdetta on nähty toteutuksessa, keskeiset toimintopolut on tarkistettu ja mahdolliset poikkeamat on yksilöity. Jätä raporttiin lyhyt yhteenveto, toteutuskuvien polut ja testitulokset. Sulje työn omat testiprosessit ja kaappausistunnot. Säilytä uusimmat tarpeelliset vertailukuvat ja käyttäjän aiemmat tiedostot.
