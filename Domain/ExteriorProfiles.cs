using System;
using System.Collections.Generic;
using System.Linq;

namespace LightCalcs.Domain
{
    /// <summary>What EN 12464-2:2025 asks of one kind of outdoor area or task.</summary>
    public sealed class ExteriorProfile
    {
        /// <summary>Row of the standard's tables, such as "8.2".</summary>
        public string Key { get; }

        /// <summary>What it is for, in LightCalcs' own words.</summary>
        public string Name { get; }
        public string NameEt { get; }
        public double AverageLx { get; }
        public double Uniformity { get; }

        /// <summary>Highest glare rating RG; null where the standard gives none.</summary>
        public double? HighestGlare { get; }

        /// <summary>Lowest colour rendering index. LightCalcs prints it, but cannot check it: light files seldom hold it.</summary>
        public int ColourRendering { get; }

        internal ExteriorProfile(string key, string name, string nameEt, double average, double uniformity, double? glare, int ra)
        {
            Key = key; Name = name; NameEt = nameEt; AverageLx = average; Uniformity = uniformity; HighestGlare = glare; ColourRendering = ra;
        }

        /// <summary>As stored in <see cref="ExteriorLighting.UtilisationProfile"/> and shown in the list.</summary>
        public string Label => Text(false);
        public string Text(bool estonian) => $"{(estonian ? NameEt : Name)} ({ExteriorProfiles.Edition}, {Key})";
        public override string ToString() => Label;

        /// <summary>Puts the values into <paramref name="e"/>; only ever on the user's choice.</summary>
        public void ApplyTo(ExteriorLighting e)
        {
            e.UtilisationProfile = Label;
            e.RequiredAverageLx = AverageLx;
            e.RequiredUniformity = Uniformity;
            e.HighestGlare = HighestGlare;
        }

        public bool Matches(ExteriorLighting e) =>
            e.RequiredAverageLx == AverageLx && e.RequiredUniformity == Uniformity && e.HighestGlare == HighestGlare;
    }

    /// <summary>
    /// The required values of outdoor work places, car parks and the grounds of buildings. They are the basic values, not the
    /// higher ones for demanding work, and nothing is filled in unless the user picks a row. All rows were checked on 2026-12-23
    /// against EVS-EN 12464-2:2025, tables 7 to 11 and 15 to 18 (docs/roadmap.md, section 8). The names are LightCalcs' own; the
    /// standard's text is not in the repository.
    /// </summary>
    public static class ExteriorProfiles
    {
        public const string Edition = "EN 12464-2:2025";

        public static readonly IReadOnlyList<ExteriorProfile> All = new[]
        {
            new ExteriorProfile("8.1", "Car park: light traffic (shops, housing, bicycles)", "Parkla: vähene liiklus (poed, elamud, rattad)", 5, 0.25, 55, 70),
            new ExteriorProfile("8.2", "Car park: medium traffic (offices, factories, stores)", "Parkla: keskmine liiklus (kontorid, tehased, kaubamajad)", 10, 0.25, 50, 70),
            new ExteriorProfile("8.5", "Car park: heavy traffic (large centres)", "Parkla: tihe liiklus (suured keskused)", 20, 0.25, 50, 70),
            new ExteriorProfile("8.3", "Car park: charging point in a lit area", "Parkla: laadimispunkt valgustatud alal", 20, 0.25, 50, 70),
            new ExteriorProfile("8.4", "Car park: charging point in an unlit area", "Parkla: laadimispunkt valgustamata alal", 10, 0.25, 50, 70),
            new ExteriorProfile("7.1", "Traffic: walkway, pedestrians only", "Liiklus: kõnnitee jalakäijatele", 5, 0.20, 50, 70),
            new ExteriorProfile("7.2", "Traffic: slow vehicles, up to 10 km/h", "Liiklus: aeglased sõidukid kuni 10 km/h", 10, 0.40, 50, 70),
            new ExteriorProfile("7.3", "Traffic: vehicles up to 40 km/h", "Liiklus: sõidukid kuni 40 km/h", 20, 0.20, 45, 70),
            new ExteriorProfile("7.4", "Traffic: mixed traffic, turning and loading places", "Liiklus: segaliiklus, ümberpööramine ja laadimine", 50, 0.40, 50, 70),
            new ExteriorProfile("7.5", "Outdoor cleaning and servicing", "Välialade puhastus ja hooldus", 50, 0.25, 50, 70),
            new ExteriorProfile("7.6", "Recycling yard: containers and sorting", "Jäätmejaam: konteinerid ja sorteerimine", 30, 0.25, 50, 70),
            new ExteriorProfile("9.1", "Building: staff yard, terrace, courtyard", "Hoone: töötajate õueala, terrass, sisehoov", 15, 0.25, 50, 80),
            new ExteriorProfile("9.2", "Building: entrance under a canopy", "Hoone: varikatusega sissepääs", 30, 0.40, null, 80),
            new ExteriorProfile("9.3", "Building: entrance without a canopy", "Hoone: varikatuseta sissepääs", 20, 0.25, null, 80),
            new ExteriorProfile("9.4", "Building: private taxi or bus waiting place", "Hoone: takso või bussi ooteala oma krundil", 20, 0.40, null, 70),
            new ExteriorProfile("9.5", "Building: outdoor stairs and ramps", "Hoone: välistrepp ja kaldtee", 20, 0.40, null, 70),
            new ExteriorProfile("9.6", "Building: shelter for bicycles, trolleys, waste", "Hoone: ratta-, käru- või jäätmevarjualune", 15, 0.40, null, 70),
            new ExteriorProfile("9.7", "Building: open vehicle ramp", "Hoone: katmata kaldtee sõidukitele", 20, 0.40, null, 70),
            new ExteriorProfile("10.1", "School, nursery: playground", "Kool, lasteaed: mänguväljak", 7.5, 0.20, 50, 70),
            new ExteriorProfile("10.2", "School, nursery: playground with equipment", "Kool, lasteaed: seadmetega mänguväljak", 10, 0.20, 50, 80),
            new ExteriorProfile("10.3", "School, nursery: supervised yard in the dark", "Kool, lasteaed: pimedal ajal valvatav õu", 30, 0.25, 50, 80),
            new ExteriorProfile("10.4", "School, nursery: ball games in the dark", "Kool, lasteaed: pallimänguplats pimedal ajal", 15, 0.40, 50, 70),
            new ExteriorProfile("11.1", "Hospital, care: yard with equipment", "Haigla, hooldekodu: seadmetega väliala", 30, 0.25, 50, 80),
            new ExteriorProfile("11.2", "Hospital, care: emergency entrance, ambulances", "Haigla, hooldekodu: erakorralise vastuvõtu sissepääs", 200, 0.40, 50, 80),
            new ExteriorProfile("11.3", "Hospital, care: balcony", "Haigla, hooldekodu: rõdu", 20, 0.25, null, 80),
            new ExteriorProfile("11.4", "Hospital, care: yard used in the dark", "Haigla, hooldekodu: pimedal ajal kasutatav hoov", 30, 0.25, 50, 80),
            new ExteriorProfile("11.5", "Hospital, care: ball games in the dark", "Haigla, hooldekodu: pallimänguplats pimedal ajal", 15, 0.40, 50, 70),
            new ExteriorProfile("15.1", "Farm: yard", "Talu: õu", 20, 0.10, 55, 70),
            new ExteriorProfile("15.2", "Farm: open machine shed", "Talu: lahtine masinakuur", 50, 0.20, 55, 70),
            new ExteriorProfile("15.3", "Farm: sorting pen for animals", "Talu: loomade sorteerimisaedik", 50, 0.20, 50, 70),
            new ExteriorProfile("16.1", "Fuel station: parking and storage", "Tankla: parkimine ja hoiuala", 5, 0.25, 50, 70),
            new ExteriorProfile("16.2", "Fuel station: drive in and out, dark surroundings", "Tankla: sisse- ja väljasõit, pime ümbrus", 20, 0.40, 45, 70),
            new ExteriorProfile("16.3", "Fuel station: drive in and out, lit surroundings", "Tankla: sisse- ja väljasõit, valgustatud ümbrus", 50, 0.40, 45, 70),
            new ExteriorProfile("16.4", "Fuel station: air, water and service points", "Tankla: õhu-, vee- ja teeninduspunktid", 150, 0.40, 45, 70),
            new ExteriorProfile("16.5", "Fuel station: reading the pumps", "Tankla: tankuri näidu lugemine", 150, 0.40, 45, 70),
            new ExteriorProfile("17.1", "Industry: short handling of large items, bulk goods", "Tööstus: suurte esemete ja puistekauba lühike käsitlemine", 20, 0.25, 55, 70),
            new ExteriorProfile("17.2", "Industry: steady handling, loading, cranes", "Tööstus: pidev käsitlemine, laadimine, kraanad", 50, 0.40, 50, 70),
            new ExteriorProfile("17.3", "Industry: covered loading platform, tools, reading addresses", "Tööstus: kaetud laadimisplatvorm, tööriistad, aadresside lugemine", 100, 0.50, 45, 70),
            new ExteriorProfile("17.4", "Industry: demanding installation, inspection", "Tööstus: nõudlik paigaldus ja ülevaatus", 200, 0.50, 45, 70),
            new ExteriorProfile("18.1", "Storage: yard with occasional traffic", "Ladu: juhusliku liiklusega hoiuala", 20, 0.25, 55, 70),
            new ExteriorProfile("18.2", "Storage: coal yard of a power station", "Ladu: elektrijaama söeväljak", 50, 0.40, 50, 70),
            new ExteriorProfile("18.3", "Storage: container terminal, heavy traffic", "Ladu: tiheda liiklusega konteineriterminal", 100, 0.40, 45, 70),
            new ExteriorProfile("18.4", "Storage: vehicles at a hazardous plant", "Ladu: sõidukite hoiuala ohtlikus ettevõttes", 20, 0.25, 55, 70),
            new ExteriorProfile("18.5", "Storage: oil, paint and other hazardous goods", "Ladu: õli, värv ja muu ohtlik kaup", 50, 0.40, 50, 70),
            new ExteriorProfile("18.6", "Transfer yard: driving", "Ümberlaadimisala: sõitmine", 50, 0.40, 50, 70),
            new ExteriorProfile("18.7", "Transfer yard: handling goods", "Ümberlaadimisala: kauba käsitlemine", 100, 0.50, 45, 70),
            new ExteriorProfile("18.8", "Transfer yard: at the gate of a warehouse", "Ümberlaadimisala: siselao värava ees", 200, 0.50, 45, 70)
        };

        /// <summary>The row the settings were filled from; null when the user wrote a description of their own.</summary>
        public static ExteriorProfile Of(ExteriorLighting e) => All.FirstOrDefault(p => p.Label == e?.UtilisationProfile);

        public static ExteriorProfile ByKey(string key) => All.FirstOrDefault(p => string.Equals(p.Key, key?.Trim(), StringComparison.OrdinalIgnoreCase));

        /// <summary>The description for the report, in its language; says so when the values are no longer the row's.</summary>
        public static string Describe(ExteriorLighting e, bool estonian)
        {
            ExteriorProfile p = Of(e);
            if (p == null) return e?.UtilisationProfile ?? "";
            return p.Text(estonian) + (p.Matches(e) ? "" : estonian ? ", nõutavaid väärtusi on muudetud" : ", required values changed");
        }
    }
}
