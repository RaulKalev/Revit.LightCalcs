using System;
using System.Collections.Generic;
using LightCalcs.Domain;

namespace LightCalcs.Report
{
    public enum TypeParameterKind { Text, Integer, LuminousFlux, Power }

    /// <summary>
    /// A shared parameter the plugin adds to the luminaire types of a project, so that schedules can show the product a light file
    /// belongs to. Revit tells shared parameters apart by GUID, and models keep them: a GUID, name or kind here never changes.
    /// </summary>
    public sealed class TypeParameter
    {
        public Guid Guid { get; }
        public string Name { get; }
        public TypeParameterKind Kind { get; }
        public string Description { get; }

        TypeParameter(string guid, string name, TypeParameterKind kind, string description)
        {
            Guid = new Guid(guid);
            Name = name;
            Kind = kind;
            Description = description;
        }

        public static readonly TypeParameter LightFile = new TypeParameter("41e3151b-f19b-452b-9de8-b5fc8b14734c", "LightCalcs_Valgusfail", TypeParameterKind.Text,
            "IES- või LDT-fail. Tee algab LightCalcsis lingitud valgusfailide kaustast või on täispikk.");
        public static readonly TypeParameter Turn = new TypeParameter("cc48625e-c39a-4437-bae3-e60f1535988a", "LightCalcs_Valguse-pööre", TypeParameterKind.Integer,
            "Valgusjaotuse pööre kraadides vastupäeva: 0, 90, 180 või 270.");
        public static readonly TypeParameter Manufacturer = new TypeParameter("a5a0640f-60d8-412f-956f-61c93588f7e9", "LightCalcs_Tootja", TypeParameterKind.Text, "Tootja valgusfaili järgi.");
        public static readonly TypeParameter Product = new TypeParameter("8e069eea-18ea-49ff-b750-0d8f251d583a", "LightCalcs_Toode", TypeParameterKind.Text, "Toote nimi valgusfaili järgi.");
        public static readonly TypeParameter Article = new TypeParameter("d983b55a-fabb-4de2-8918-98ea56578022", "LightCalcs_Tootekood", TypeParameterKind.Text, "Tootekood valgusfaili järgi.");
        public static readonly TypeParameter Flux = new TypeParameter("017e4dfc-433f-4d94-9aa8-69b392baa01c", "LightCalcs_Valgusvoog", TypeParameterKind.LuminousFlux, "Valgusti valgusvoog valgusfaili järgi; 0 = teadmata.");
        public static readonly TypeParameter Power = new TypeParameter("37c0cee0-03e9-440d-9b46-12059f10891e", "LightCalcs_Võimsus", TypeParameterKind.Power, "Valgusti võimsus valgusfaili järgi; 0 = failis puudub.");
        public static readonly TypeParameter ColourTemperature = new TypeParameter("54da99bc-63fd-4e57-b704-6afa8332bd40", "LightCalcs_Värvsustemperatuur", TypeParameterKind.Text, "Värvsustemperatuur valgusfaili järgi.");

        public static readonly IReadOnlyList<TypeParameter> All = new[] { LightFile, Turn, Manufacturer, Product, Article, Flux, Power, ColourTemperature };

        /// <summary>
        /// The values of a type with this light file: text, or a number (degrees, lm, W). What the file does not say is empty or 0,
        /// so that nothing of a product chosen before stays.
        /// </summary>
        /// <param name="folder">The linked folder of light files (<see cref="TypeLightFile.ToStored"/>).</param>
        public static Dictionary<TypeParameter, object> ValuesOf(LuminaireTypeMapping chosen, LuminaireArticle product, string folder) => new Dictionary<TypeParameter, object>
        {
            [LightFile] = TypeLightFile.ToStored(chosen.PhotometricFilePath, folder),
            [Turn] = (double)chosen.PhotometryTurnDeg,
            [Manufacturer] = product.Manufacturer,
            [Product] = product.Name,
            [Article] = product.ArticleNumber,
            [Flux] = product.FluxLm ?? 0,
            [Power] = product.PowerW ?? 0,
            [ColourTemperature] = product.ColorTemperature
        };
    }
}
