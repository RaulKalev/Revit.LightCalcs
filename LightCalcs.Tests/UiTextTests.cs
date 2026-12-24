using System;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.UI.Language;
using Xunit;

namespace LightCalcs.Tests
{
    public sealed class UiTextTests : IDisposable
    {
        public UiTextTests() { UiText.Language = UiLanguage.Estonian; }
        public void Dispose() { UiText.Language = UiLanguage.English; }

        [Theory]
        [InlineData("Read rooms", null)]                                                        // whatever it says, it is not English
        [InlineData("average ≥ 500 lx, uniformity ≥ 0.6", "keskmine ≥ 500 lx, ühtlus ≥ 0.6")]    // part by part
        [InlineData("Area 'Office. Model' deleted.", "Ala 'Office. Model' on kustutatud.")]       // a user's name stays
        [InlineData("Area 'Wall' restored.", "Ala 'Wall' on taastatud.")]
        [InlineData("The areas could not be stored: no access.", "Alasid ei saanud salvestada: no access.")]     // Windows' own words stay
        [InlineData("line 7: 'x' is not a number (tilt angle).", "rida 7: 'x' pole arv (kaldenurk).")]
        [InlineData("6 luminaires", "6 valgustit")]
        [InlineData("1 luminaire", "1 valgusti")]
        [InlineData("These keys are already used: Save now.", "Need klahvid on juba kasutusel: Salvesta kohe.")]
        [InlineData("Note: where the model has no floor or ceiling, plain ones with the area's reflectances are shown.", "Märkus: kus mudelis pole põrandat ega lage, on näha lihtsad pinnad ala peegeldusteguritega.")]
        [InlineData("Results ready for 'Ala 1': 17:36:10 — 1 warning: check the direction of the asymmetric light of EL : LC-TEST-B", "Tulemused on valmis alale 'Ala 1': 17:36:10 — 1 hoiatus: kontrolli asümmeetrilise valguse suunda: EL : LC-TEST-B")]
        [InlineData("Results ready for 'Ala 1': 17:36:10 — 2 warnings: a; b", "Tulemused on valmis alale 'Ala 1': 17:36:10 — 2 hoiatust: a; b")]
        [InlineData("101 Klass: the room is 2.70 m high in DIALux, 3.00 m when it was sent.", "101 Klass: ruumi kõrgus on DIALuxis 2.70 m, saatmisel oli see 3.00 m.")]
        [InlineData("2 change(s) made in Revit. Undo in Revit takes them back. Not made: 1, see the notes in the list.", "Revitis tehtud muudatusi: 2. Reviti Undo võtab need tagasi. Tegemata jäi 1, vaata märkusi loendis.")]
        [InlineData("Compared with the area Korrus 1, sent 2026-12-23 19:00. 3 change(s), 12 luminaire(s) as they were.", "Võrreldud alaga Korrus 1, saadetud 2026-12-23 19:00. Muudatusi 3, muutmata valgusteid 12.")]
        [InlineData("Pind 1: 2.1 m². It is on the floor. Enter its height in the table if it is higher.", "Pind 1: 2.1 m². See on põrandal. Kui pind on kõrgemal, sisesta kõrgus tabelis.")]
        [InlineData("Trepp 1: 10 astet. Treads found: 10, landings: 1. Check them in the plan.", "Trepp 1: 10 astet. Leitud astmeid: 10, podeste: 1. Kontrolli neid plaanil.")]
        [InlineData("Illuminance heatmap rendered: 285 points on 'Level 1(1)'. 1 zone drawn on 'Level 1(1)' (1 fail).", "Valgustustihedus: värvikaart joonistati vaatesse 'Level 1(1)', punkte 285. Vaatesse 'Level 1(1)' joonistati 1 tsoon (1 ei vasta).")]
        [InlineData("3 zones drawn on 'Level 1' (2 pass, 1 fail).", "Vaatesse 'Level 1' joonistati 3 tsooni (2 vastab, 1 ei vasta).")]
        [InlineData("The fewest luminaires come first. 3 layouts were calculated. These cannot be placed yet. This family is placed on a ceiling, and there is none 2.7 m above the floor. The ceiling is at 3 m: enter that as the mounting height.",
            "Väikseima valgustite arvuga on eespool. Arvutati 3 paigutust. Neid ei saa veel paigutada. See perekond paigaldatakse lakke, kuid 2.7 m kõrgusel põrandast lage pole. Lagi on kõrgusel 3 m: sisesta see paigalduskõrguseks.")]
        [InlineData("The fewest luminaires come first. 3 layouts were calculated. These cannot be placed yet. This family goes into a ceiling of the open model, and here the ceiling is in a linked model. Use a face-based or level-based family.",
            "Väikseima valgustite arvuga on eespool. Arvutati 3 paigutust. Neid ei saa veel paigutada. See perekond paigaldatakse avatud mudeli lakke, kuid siin on lagi lingitud mudelis. Kasuta pinna- või korrusepõhist perekonda.")]
        [InlineData("4 luminaires placed and 1 removed. Run the calculation to get the area's results. To take it back, press Undo in Revit and then Refresh on the Luminaires page.",
            "4 valgustit paigutatud ja 1 eemaldatud. Ala tulemuste saamiseks käivita arvutus. Tagasivõtmiseks vajuta Revitis Undo ja siis lehel Valgustid Värskenda.")]
        [InlineData("5 luminaires placed. 1 of them did not come into the area's list: check them in Revit. Run the calculation to get the area's results.",
            "5 valgustit paigutatud. Neist 1 ei jõudnud ala loendisse: kontrolli neid Revitis. Ala tulemuste saamiseks käivita arvutus.")]
        [InlineData("2.67 m apart along the longest wall, 2 m across; 4 places outside the room left out", "vahe piki pikimat seina 2.67 m, risti 2 m; ruumist väljapoole jäi 4 kohta")]
        [InlineData("2.67 m apart along the longest wall, 2 m across", "vahe piki pikimat seina 2.67 m, risti 2 m")]
        [InlineData("Something nobody translated", "Something nobody translated")]
        [InlineData("", "")]
        [InlineData("12.5 lx", "12.5 lx")]
        [InlineData("Not saved in Revit yet: 2 type(s). Another light file or turn in Revit: 'EL : V1D, Klassiruum; EL : V2'", "Revitis veel salvestamata tüüpe: 2. Revitis on teine valgusfail või pööre: 'EL : V1D, Klassiruum; EL : V2'")]
        [InlineData("Light file saved in Revit on 1 type(s). Shared parameters added to the project: 8.", "Valgusfail salvestati Revitis. Tüüpe: 1. Projekti lisatud jagatud parameetreid: 8.")]
        [InlineData("No light file was saved on a type. 'EL : V1D, Süvistatav' is borrowed by another user.", "Ühtegi valgusfaili tüübile ei salvestatud. 'EL : V1D, Süvistatav' on teise kasutaja käes.")]
        [InlineData("'Käsiteadusti 1' removed. It comes back at the next refresh from the model, unless its family is unticked under Equipment from model.", "'Käsiteadusti 1' on eemaldatud. Järgmisel mudelist värskendamisel tuleb see tagasi, kui selle family jääb märgituks aknas „Vahendid mudelist“.")]
        [InlineData("24 piece(s) of equipment in 3 area(s). Run the calculation to see the light on their fronts. 2 have no height in the model: enter it in the table.", "Vahendeid: 24, alasid: 3. Esiküljele langeva valguse nägemiseks käivita arvutus. Mudelis puudub kõrgus 2 vahendil: sisesta see tabelis.")]
        [InlineData("Refreshed from the model: 2 wall type(s), 8 segment(s). Wall types kept. 4 piece(s) of safety equipment.", "Mudelist värskendatud: 2 seinatüüpi, 8 lõiku. Seinatüübid jäid alles. Turvavahendeid: 4.")]
        [InlineData("T4 Koridor: 27.6 m², 1 wall type(s), 2 luminaire(s). 4 piece(s) of safety equipment.", null)]
        [InlineData("Boundary selected: 28 m², 1 line style(s), 6 segments. 3 piece(s) of safety equipment.", null)]
        [InlineData("Updated from the model: 2 moved, 1 new. Run the calculation again to update the results.",
            "Mudelist värskendatud: 2 nihutatud, 1 uut. Tulemuste uuendamiseks käivita arvutus uuesti.")]
        [InlineData("Updated from the model: rooms changed, 3 deleted (removed).", "Mudelist värskendatud: ruumid muutusid, 3 kustutatud (eemaldati).")]
        [InlineData("2 room(s) could not be read and stay as they were.", "2 ruumi ei saanud lugeda ja need jäid endiseks.")]
        public void TranslatesWholeTextsPatternsAndParts(string text, string expected)
        {
            if (expected == null) Assert.NotEqual(text, UiText.T(text));
            else Assert.Equal(expected, UiText.T(text));
        }

        [Theory]
        [InlineData("EL_Hadavalgusti : T1.1 TM: The file has 57 lamp sets; the first one is used.", "EL_Hadavalgusti : T1.1 TM: Failis on 57 lambikomplekti; kasutatakse esimest.")]
        [InlineData("check the direction of the asymmetric light of EL : LC-TEST-B", "kontrolli asümmeetrilise valguse suunda: EL : LC-TEST-B")]
        [InlineData("glazing is calculated as opaque", null)]
        [InlineData("EL : V1: something nobody translated", "EL : V1: something nobody translated")]
        public void WarningKeepsTheNameInFrontOfIt(string text, string expected)
        {
            string shown = UiText.Warning(text);
            if (expected == null) Assert.NotEqual(text, shown);
            else Assert.Equal(expected, shown);
            string status = UiText.T("Results ready: 17:47:30 — 2 warnings: " + shown + "; " + shown);      // the status line translates it again
            Assert.Equal("Tulemused on valmis: 17:47:30 — 2 hoiatust: " + shown + "; " + shown, status);
        }

        [Fact]
        public void EnglishStaysAsItIs()
        {
            UiText.Language = UiLanguage.English;
            Assert.Equal("Read rooms", UiText.T("Read rooms"));
            Assert.Equal("Go to Model", UiText.T("Go to {0}", "Model"));
        }

        [Fact]
        public void PatternWithValuesTranslatesTheValues() => Assert.Contains("Mudel", UiText.T("Go to {0}", "Model"));

        [Fact]
        public void PlaceLeftOutOfATranslationHoldsOnlyAnEnding() => Assert.Contains("12 m²", UiText.T("6 luminaires · 12 m²"));

        [Fact]
        public void TextPutTogetherFromParts() => Assert.Equal("5 valgusfaili 742-st, 3 ei saa kasutada; 171 ühesugust koopiat jäeti välja",
            UiText.T("5 of 742 light files, 3 cannot be used; 171 identical copies not shown"));

        [Fact]
        public void RoomTypesHaveTheirOwnNames()
        {
            foreach (RoomProfile p in RoomProfiles.All) Assert.False(string.IsNullOrWhiteSpace(UiText.T(p.Name)));
            RoomProfile some = RoomProfiles.All.First(p => p.Name != p.NameEt);
            Assert.NotEqual(some.Name, UiText.T(some.Name));
        }

        [Fact]
        public void EveryTranslationCanBeFormatted()
        {
            foreach (var e in EstonianTexts.All)
            {
                Assert.False(string.IsNullOrWhiteSpace(e.Value), e.Key);
                string.Format(e.Value.Replace("{{", "").Replace("}}", ""), Enumerable.Repeat((object)"x", 12).ToArray());
            }
        }

        [Fact]
        public void LanguageCodes()
        {
            Assert.Equal(UiLanguage.Estonian, UiText.FromCode(UiText.Code(UiLanguage.Estonian)));
            Assert.Equal(UiLanguage.English, UiText.FromCode(null));
            Assert.Equal(UiLanguage.English, UiText.FromCode("xx"));
        }
    }
}
