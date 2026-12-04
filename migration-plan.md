# Numeris Core Completion Plan

## Summary

Tavoite on saada Numeriksen tärkeimmät toiminnot luotettavasti toimimaan ennen ulkonäön hiomista: live-integraatiot, vanhan Numeriksen (Tauri) tunnusten migraatio, synkronoinnit, asetusten pysyvyys ja packaged/unpackaged-ajon smoke testit.

Core-toteutuksen aiempi viimeistelysuunnitelma ja historialliset testitulokset on koottu 30.10.2026 tiedostoon `TESTING_AND_MAINTAINABILITY.md`. Siinä erotetaan toteutuneet tarkistukset, niiden ajankohdat ja jäljellä olevat varmennusrajat. Tämän migraatiodokumentin vanhat työvaihekirjaukset eivät yksin kuvaa nykyistä julkaisuvalmiutta; toteutuksen nykyiset sopimukset ovat lähdekoodissa ja `AGENTS.md`:ssä.

## Execution Status 2026-05-06

- Toteutettu: legacy-importti Web Analyticsille, Cloudflarelle ja Search Consolelle; `CredentialVault`-pohjainen salaisuuksien tallennus; lähdekohtaiset Sources-ViewModelit; Test/Sync/Delete-polut; `SettingsStore`; MVVM Toolkit partial property -muutos; CrUX/PageSpeed/Bing core-integraatiot; bounded raw JSON -tallennus; `SiteIdentity`-normalisointi.
- Kovennettu: integraatioiden UI-virheet kulkevat sanitointipolun kautta, ja `ConnectionTestResult` pidetään yksinkertaisena `Ok` + `Message` -sopimuksena.
- Varmistettava: `dotnet build`, `Numeris.Tests`-harness, Numeris-live-migraatio, API-kohtaiset Test/Sync-smoke-testit sekä packaged/unpackaged-käynnistykset.

## Key Changes

- Schema-version tarkistus tehdään ennen schema/default-kirjoituksia. Tuleva tai virheellinen fallback-versio estää migraation muuttamatta tietokantaa; jokainen valmistunut migraatio tallentaa oman versionumeronsa, jotta keskeytynyt ketju jatkuu oikeasta kohdasta.

- Schema v8 korjaa tallennetut Bingin WCF-päivämäärät ISO-päiviksi käynnistyksen migraatiossa ennen raporttien latausta. Samalle päivälle osuvat rivit säilyttävät tuoreimman tuloksen.

### 1. Lukitse nykyinen Web Analytics -korjaus

- Viimeistele ja committoi nykyiset muutokset: Numeris Web Analytics -migraatio, manuaalinen site tag mapping, tarkempi GraphQL-virheviesti ja PasswordBox-tokenin eksplisiittinen lukeminen.
- Varmista, että Uusi Numeris käynnistyessään tuo vanhan Numeriksen (Tauri) `numeris.db`:stä:
  - Web Analytics account id
  - Web Analytics API token
  - `web_analytics_sites` domain/site_tag mappingit
- Päivitä Sources-tekstit niin, ettei käyttäjää ohjata pakollisesti `Discover sites` -polkuun. `Sync` on ensisijainen, `Discover sites` on valinnainen debug/discovery-toiminto.

### 2. Laajenna Vanha Numeris (Tauri) -> Numeris (WinUI) credential-migraatio kaikkiin integraatioihin

- Lisää sama migraatiomalli Cloudflare-zone-yhteyksille:
  - domain
  - zone id
  - Cloudflare token
  - connection status/config
- Lisää sama migraatiomalli Search Consolelle:
  - client id
  - client secret
  - refresh token jos Numeris tallensi sen
  - tallennetut site/property-valinnat jos niitä löytyy Numeris-configista
- Tokenit tallennetaan aina Numeriksen `CredentialVault`iin, ei lähdekoodiin eikä SQLite-configiin uutena plain text -arvona.
- Migraatio saa lukea vanhan Numeriksen (Tauri) plain text fallback-tokenin, koska Tauri käytti sitä jo. Fallbackia luetaan vain, jos Numeriksen vault-tunnus ja legacy Credential Manager -tunnus puuttuvat, ja löydetty arvo siirretään Numeriksen vaultiin.
- Migraatio on idempotentti: käynnistyksen toistaminen ei duplikoi rivejä eikä tyhjennä toimivia mappingeja.

### 3. Lisää integraatioiden diagnostiset testipolut

- Lisää Sources-sivulle jokaiselle integraatiolle erillinen `Test`-polku ennen `Sync`-polkua:
  - Cloudflare zone analytics: validoi zone endpoint ja pieni GraphQL-kysely.
  - Web Analytics: validoi token pienellä GraphQL account queryllä ja käyttää tallennettua site_tagia, ei RUM discoveryä.
  - Search Console: validoi refresh tokenilla access token ja listaa ensimmäinen property.
- Virheviestit erotellaan:
  - token puuttuu
  - token tallennettu mutta Cloudflare/Google palauttaa 401
  - account/zone mismatch
  - site_tag puuttuu
  - API palauttaa tyhjän datasetin
- Virheviesteissä ei näytetä tokenia, mutta näytetään account id/domain/status code ja API:n virheteksti.

### 4. Tee synkronoinneista luotettavia ja yhdenmukaisia

- Web Analytics sync käyttää aina tallennettuja `web_analytics_sites`-rivejä. `Discover sites` ei saa olla pakollinen.
- Cloudflare, Web Analytics ja Search Console syncit päivittävät `connections.last_sync` ja `connections.status` vain onnistuneen synkin jälkeen.
- Päivitä Web Analyticsin nykyinen virhe `"No sites discovered yet — press Discover sites first"` muotoon, joka ohjaa migroituun/manuaaliseen site tagiin.
- Tarkista kaikki Dapper-parametrit, joissa SQL käyttää snake_case/lowercase-parametreja, ja varmista eksplisiittiset nimet.
- Vertaa päivämäärärajauksia vanhaan Numeris (Tauri) -sovellukseen: 7d/30d/90d/all eivät saa hakea eri rangea Numeriksessa kuin Taurissa.

### 5. Lisää asetusten pysyvyys ilman UI-polishia

- Toteuta kevyt `SettingsStore`:
  - packaged: `ApplicationData.Current.LocalFolder` tai sama `AppPaths.DataDir`
  - unpackaged: `%LocalAppData%\Numeris\settings.json`
- Tallenna vähintään:
  - selected period
  - selected domain
  - viimeksi avattu sivu
- Älä rakenna vielä hienoa asetussivua. Riittää, että ShellViewModel lataa ja tallentaa arvot.

### 6. Korjaa WinUI/MSIX-tekninen velka ennen ulkonäköä

- Korjaa tai aikatauluta MVVM Toolkit `MVVMTK0045` -varoitukset muuttamalla WinUI ViewModelien `[ObservableProperty] private field` -malli partial property -malliin.
- Tämä on tärkeää ennen packaged/MSIX-jakelua, koska Microsoftin nykyinen ohje sanoo kenttämuodon olevan WinRT/AOT-yhteensopimaton.
- Tee muutos vaiheittain ViewModel kerrallaan, ei samalla kertaa integraatiokorjausten kanssa.

### 7. Core smoke test ja commit-järjestys

- Commit 1: Web Analytics token/site migration + sync flow fix.
- Commit 2: Cloudflare ja Search Console Numeris-migraatiot.
- Commit 3: integraatioiden Test-polut ja tarkemmat virheviestit.
- Commit 4: SettingsStore ja shell-valintojen pysyvyys.
- Commit 5: MVVMTK0045-korjaukset tai erillinen teknisen velan commit.
- Commit 6: smoke test -korjaukset packaged/unpackaged-ajolle.

### 8. Lisää uudet live-lähteet vanhan Numeriksen (Tauri) ulkopuolelta

- Lisää Web Performance -lähde, joka yhdistää CrUX Report API:n ja PageSpeed Insights API:n:
  - yksi CrUX API key `CredentialVault`iin
  - yksi PageSpeed API key `CredentialVault`iin; käyttäjä voi käyttää samaa Google Cloud -avainta, jos molemmat API:t on sallittu
  - `performance_urls`-lista, jossa oletuksena `https://finnvek.com/` ja `https://knittoolsapp.com/`
  - käyttäjä voi lisätä lisä-URL:eja manuaalisesti myöhemmin
  - CrUX haetaan `records:queryHistoryRecord`-metodilla origin- ja URL-tasolla
  - PageSpeed ajetaan MOBILE- ja DESKTOP-strategioilla
- Lisää Microsoft Bing Webmaster Tools -lähde:
  - API key `CredentialVault`iin, ei OAuthia
  - verified site URL:t muodossa `https://finnvek.com/` ja `https://knittoolsapp.com/`
  - synkki kutsuu read-only Webmaster API -metodeja; mutatoivia submit/block/remove/save-toimintoja ei tehdä automaattisesti
- Tallenna uudet API-vastaukset sekä normalisoituun muotoon että raw JSONina, jotta "kaikki mahdollinen" data säilyy vaikka dashboard-mallia tarkennetaan myöhemmin.

## Public Interfaces / Types

- `LegacyDataMigrationService` toimii yleisenä legacy-importtipalveluna. Vanhan Numeris-lähteen polut ja credential-service pidetään keskitettynä `LegacyAppSource`-määrittelyssä.
- `WebAnalyticsConnectionConfig` saa pitää `ImportSource`-tyyppisen metatiedon, mutta token ei kuulu configiin uutena Numeris-datana.
- Lisää `SettingsStore` palveluna DI-containeriin.
- Test-tuloksille käytetään yhteistä kevyttä result-mallia `ConnectionTestResult { bool Ok; string Message; }`, jotta SourcesViewModel ei rakenna kaikkia statusviestejä ad hoc. HTTP-status pysyy `ApiRequestException`-polussa ja sanitisoidussa viestissä.
- Ei lisätä Play Store live -integraatiota tässä passissa. Play Store -taulut ja mock-data jäävät ennalleen.

## Test Plan

- Schema v11 removes retired Google Analytics connection metadata and all six report tables. Startup removes its two CredentialVault resources; other integrations and their data are preserved.
- Desktop schema v12 adds the isolated KnitTools reporting cache. The existing Android transfer continues to write a schema-11 snapshot, and the MCP website allowlist supports both desktop schemas.
- Desktop schema v13 separates publisher fields from the report preview and preserves pending vault cleanup across resets. MCP also opens v13 with the same website allowlist.
- Schema v9 refreshes Cloudflare and Web Analytics breakdown caches as daily groups. It removes only the old overlapping period aggregates; daily totals, connection settings and credentials are preserved. Subsequent report refreshes refill the breakdowns, with each logical result committed in one transaction.

- Build: `dotnet build C:\Dev\Numeris\Numeris.slnx` palauttaa `0 Error(s)`.
- Migration:
  - käynnistä Numeris ilman manuaalista tokenin syöttöä
  - Web Analytics account id ja `knittoolsapp.com` site tag näkyvät Sourcesissa
  - Sync käyttää legacy-tuonnissa Numeriksen vaultiin siirrettyä tokenia
- Cloudflare:
  - Test Cloudflare onnistuu olemassa olevalla domain/zone/token-yhdistelmällä
  - Sync kirjoittaa `cloudflare_traffic` ja `cloudflare_status_codes` rivejä
- Web Analytics:
  - älä paina Discover sites
  - paina Sync
  - `web_analytics_daily`, `web_analytics_referrers`, `web_analytics_pages`, `web_analytics_countries` päivittyvät
- Search Console:
  - Test/Connect käyttää tallennettua refresh tokenia jos se löytyy
  - Sync kirjoittaa `search_console` ja related-taulut
- Persistence:
  - vaihda period/domain/sivu
  - sulje ja avaa appi
  - valinnat palautuvat
- Packaged/unpackaged:
  - testaa sekä `Numeris (Package)` että `Numeris (Unpackaged)` Visual Studiossa
  - varmista että molemmat käyttävät oikeaa datahakemistoa ja eivät hukkaa credentialeja

## Assumptions

- Ulkonäkö, brändiassetit, animaatiot, spacing ja viimeistelty layout tehdään vasta core-toiminnallisuuden jälkeen.
- Salaisuuksia ei kovakoodata lähdekoodiin eikä commitata. "Valmiiksi koodissa" toteutetaan automaattisena paikallisena migraationa vanhan Numeriksen (Tauri) olemassa olevista tiedoista.
- Cloudflaren nykyisten virallisten docsien mukaan GraphQL Analytics API tarvitsee `Account -> Account Analytics -> Read`; RUM site discovery on eri asia ja voi vaatia eri oikeuden.
- Numeriksen olemassa olevia vault-tunnuksia ei korvata legacy-tuonnissa. Puuttuva tunnus luetaan ensin vanhan Numeriksen (Tauri) Credential Manager -kohteesta ja vasta sitten vanhasta plain text fallbackista.
