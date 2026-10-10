# Numeriksen Windows-asentaja

EXE-asentaja asentaa nykyisen sovelluksen Windows x64 -koneelle käyttäjäkohtaisesti
hakemistoon `%LocalAppData%\Programs\Numeris`. Asennus lisää Käynnistä-valikon
pikakuvakkeen ja Windowsin **Asennetut sovellukset** -luetteloon Numeriksen ja
sen poistotoiminnon. Työpöydän pikakuvakkeen voi valita asennuksessa.

Asentaja sisältää .NET- ja Windows App SDK -ajonaikaiset kirjastot. Sovellus
pysyy unpackaged-muodossa, joten nykyinen tietokanta ja asetukset säilyvät
hakemistossa `%LocalAppData%\Numeris`. Asentaja ja poistotoiminto eivät poista
tätä datahakemistoa tai CredentialVaultin tunnuksia.

## Lataaminen GitHubista

[Numeris 1.0.0 -julkaisu](https://github.com/Insaner1980/Numeris/releases/tag/v1.0.0)
sisältää molemmat muodot:

- `Numeris-1.0.0-Setup-x64.exe` on asennettava sovellus.
- **Source code (zip)** ja **Source code (tar.gz)** sisältävät saman version
  lähdekoodin jatkokehitystä varten.

Lähdekoodi tallennetaan Git-haaraan ja julkaisun `v1.0.0`-tagiin. Valmis asentaja
tallennetaan julkaisun liitteeksi GitHub Releasesiin.

## Asentajan luominen

Rakentamiseen tarvitaan projektin nykyinen .NET/WinUI-työkaluketju ja
[Inno Setup 7](https://jrsoftware.org/isdl.php). Inno Setupin voi asentaa näin:

```powershell
winget install --id JRSoftware.InnoSetup.7 --exact --source winget --scope user
```

Suorita projektin juuresta:

```powershell
.\tools\build-installer.ps1 -Version 1.0.0
```

Skripti julkaisee nykyisen työpuun Release-version ja tulostaa valmiin
`Numeris-1.0.0-Setup-x64.exe`-tiedoston polun. Tulokset ovat gitin ohittamassa
`reports\installer`-hakemistossa. Muussa paikassa olevan Inno Setup -kääntäjän
voi antaa parametrilla `-IsccPath C:\polku\ISCC.exe`.

## Myöhemmät päivitykset

Lisäominaisuuksien valmistuttua rakenna uusi asentaja suuremmalla versionumerolla,
esimerkiksi `1.0.1`, ja suorita se. Pidä `installer\Numeris.iss`-tiedoston
`AppId` ennallaan: uudet versiot päivittävät saman asennuksen ja käyttävät samaa
datahakemistoa. Sulje Numeris ennen päivitystä.

Asentaja on allekirjoittamaton. Windows-rekisteröinti ei ole digitaalinen
allekirjoitus; luotettu julkaisija edellyttää erillistä koodin allekirjoitusvarmennetta.
