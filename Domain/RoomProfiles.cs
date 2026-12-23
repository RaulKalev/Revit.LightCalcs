using System;
using System.Collections.Generic;
using System.Linq;

namespace LightCalcs.Domain
{
    /// <summary>What EN 12464-1:2021 asks of one kind of room or task.</summary>
    public sealed class RoomProfile
    {
        /// <summary>Row of the standard's tables, such as "34.2".</summary>
        public string Key { get; }

        /// <summary>What it is for, in LightCalcs' own words.</summary>
        public string Name { get; }
        public string NameEt { get; }
        public double AverageLx { get; }
        public double Uniformity { get; }
        public double HighestUgr { get; }
        public double? CylindricalLx { get; }
        public double? WallLx { get; }
        public double? CeilingLx { get; }

        /// <summary>The average and uniformity count on the floor, not at desk height; the area's calculation height is the user's to set.</summary>
        public bool OnFloor { get; }

        internal RoomProfile(string key, string name, string nameEt, double average, double uniformity, double ugr, double? cylindrical, double? wall, double? ceiling, bool onFloor = false)
        {
            Key = key; Name = name; NameEt = nameEt; AverageLx = average; Uniformity = uniformity; HighestUgr = ugr;
            CylindricalLx = cylindrical; WallLx = wall; CeilingLx = ceiling; OnFloor = onFloor;
        }

        /// <summary>As stored in <see cref="NormalLighting.UtilisationProfile"/> and shown in the list.</summary>
        public string Label => Text(false);
        public string Text(bool estonian) => $"{(estonian ? NameEt : Name)} ({RoomProfiles.Edition}, {Key})";
        public override string ToString() => Label;

        /// <summary>Puts the values into <paramref name="n"/>; only ever on the user's choice.</summary>
        public void ApplyTo(NormalLighting n)
        {
            n.UtilisationProfile = Label;
            n.RequiredAverageLx = AverageLx;
            n.RequiredUniformity = Uniformity;
            n.HighestUgr = HighestUgr;
            n.RequiredCylindricalLx = CylindricalLx;
            n.RequiredWallLx = WallLx;
            n.RequiredCeilingLx = CeilingLx;
        }

        public bool Matches(NormalLighting n) =>
            n.RequiredAverageLx == AverageLx && n.RequiredUniformity == Uniformity && n.HighestUgr == HighestUgr &&
            n.RequiredCylindricalLx == CylindricalLx && n.RequiredWallLx == WallLx && n.RequiredCeilingLx == CeilingLx;
    }

    /// <summary>
    /// The required values of common rooms. They are the basic values, not the higher ones for demanding work, and nothing is
    /// filled in unless the user picks a row. All rows were checked on 2026-12-23 against EVS-EN 12464-1:2021 (docs/roadmap.md,
    /// section 8). The names are LightCalcs' own; the standard's text is not in the repository.
    /// </summary>
    public static class RoomProfiles
    {
        public const string Edition = "EN 12464-1:2021";

        public static readonly IReadOnlyList<RoomProfile> All = new[]
        {
            new RoomProfile("34.1", "Office: filing and copying", "Büroo: paljundus ja dokumendid", 300, 0.4, 19, 100, 100, 75),
            new RoomProfile("34.2", "Office: desk and screen work", "Büroo: kirjutus- ja arvutitöö", 500, 0.6, 19, 150, 150, 100),
            new RoomProfile("34.3", "Office: technical drawing", "Büroo: tehniline joonestamine", 750, 0.7, 16, 150, 150, 100),
            new RoomProfile("34.4", "Office: CAD work", "Büroo: CAD-töökohad", 500, 0.6, 19, 150, 150, 100),
            new RoomProfile("34.5.1", "Office: meeting room", "Büroo: nõupidamisruum", 500, 0.6, 19, 150, 150, 100),
            new RoomProfile("34.6", "Office: reception desk", "Büroo: vastuvõtulaud", 300, 0.6, 22, 100, 100, 75),
            new RoomProfile("34.7", "Office: archive", "Büroo: arhiiv", 200, 0.4, 25, 75, 75, 50),
            new RoomProfile("44.1", "School: classroom", "Kool: klassiruum", 500, 0.6, 19, 150, 150, 100),
            new RoomProfile("44.2", "School: lecture hall", "Kool: auditoorium", 500, 0.6, 19, 150, 150, 50),
            new RoomProfile("44.11", "School: computer room", "Kool: arvutiklass", 300, 0.6, 19, 100, 100, 75),
            new RoomProfile("44.14", "School: laboratory", "Kool: labor ja praktikaruum", 500, 0.6, 19, 150, 150, 100),
            new RoomProfile("44.18", "School: entrance hall", "Kool: fuajee", 200, 0.4, 22, 75, 75, 50),
            new RoomProfile("44.19", "School: corridor", "Kool: koridor", 100, 0.4, 25, 50, 50, 30, onFloor: true),
            new RoomProfile("44.20", "School: stairs", "Kool: trepp", 150, 0.4, 25, 50, 50, 30, onFloor: true),
            new RoomProfile("44.21", "School: common room, assembly hall", "Kool: puhkeruum ja aula", 200, 0.4, 22, 75, 75, 50),
            new RoomProfile("44.22", "School: teachers' room", "Kool: õpetajate tuba", 300, 0.6, 19, 100, 100, 50),
            new RoomProfile("44.24", "School: library, reading", "Kool: raamatukogu lugemisala", 500, 0.6, 19, 100, 100, 50),
            new RoomProfile("44.26", "School: sports hall", "Kool: võimla", 300, 0.6, 22, 100, 75, 30),
            new RoomProfile("43.1", "Nursery: play room", "Lasteaed: mänguruum", 300, 0.4, 22, 100, 100, 75),
            new RoomProfile("9.1", "Corridor", "Koridor", 100, 0.4, 28, 50, 50, 30, onFloor: true),
            new RoomProfile("9.2", "Stairs", "Trepp", 100, 0.4, 25, 50, 50, 30, onFloor: true),
            new RoomProfile("9.4", "In front of lifts", "Liftiesine", 200, 0.4, 25, 75, 75, 50, onFloor: true),
            new RoomProfile("10.1", "Canteen, break room", "Söökla, kohvinurk", 200, 0.4, 22, 75, 75, 50),
            new RoomProfile("10.2", "Rest room", "Puhkeruum", 100, 0.4, 22, 50, 50, 30),
            new RoomProfile("10.4", "Cloakroom, washroom, toilet", "Garderoob, pesuruum, WC", 200, 0.4, 25, 75, 75, 50),
            new RoomProfile("10.6", "First aid room", "Meditsiiniruum", 500, 0.6, 19, 150, 150, 100),
            new RoomProfile("11.1", "Plant or switchgear room", "Tehnoruum, kilbiruum", 200, 0.4, 25, 50, 50, 30),
            new RoomProfile("12.1", "Store room", "Laoruum", 100, 0.4, 25, 50, 50, 30)
        };

        /// <summary>The row the settings were filled from; null when the user wrote a description of their own.</summary>
        public static RoomProfile Of(NormalLighting n) => All.FirstOrDefault(p => p.Label == n?.UtilisationProfile);

        public static RoomProfile ByKey(string key) => All.FirstOrDefault(p => string.Equals(p.Key, key?.Trim(), StringComparison.OrdinalIgnoreCase));

        /// <summary>The description for the report, in its language; says so when the values are no longer the row's.</summary>
        public static string Describe(NormalLighting n, bool estonian)
        {
            RoomProfile p = Of(n);
            if (p == null) return n?.UtilisationProfile ?? "";
            return p.Text(estonian) + (p.Matches(n) ? "" : estonian ? ", nõutavaid väärtusi on muudetud" : ", required values changed");
        }
    }
}
