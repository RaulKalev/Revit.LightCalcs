using LightCalcs.Domain;

namespace LightCalcs.Report
{
    /// <summary>The texts of photorealistic pictures.</summary>
    public partial class ReportText
    {
        public string PhotoCaption(CalculationMode mode) =>
            mode == CalculationMode.Normal ? L("photorealistic picture of the normal lighting", "tavavalgustuse fotorealistlik pilt")
            : mode == CalculationMode.Exterior ? L("photorealistic picture of the outdoor lighting", "välisvalgustuse fotorealistlik pilt")
            : L("photorealistic picture of the emergency lighting", "avariivalgustuse fotorealistlik pilt");
    }
}
