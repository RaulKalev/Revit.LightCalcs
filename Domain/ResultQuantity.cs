namespace LightCalcs.Domain
{
    /// <summary>
    /// A scalar quantity a calculation produces at every grid point. Its unit, format, colour range, legend and
    /// contour rules live in <see cref="QuantityRegistry"/>.
    ///
    /// APPEND-ONLY: the values are persisted as integers (report options in project files, job outputs). Never
    /// renumber or reuse a value; add new members with new numbers.
    /// </summary>
    public enum ResultQuantity
    {
        /// <summary>Horizontal illuminance E in lux.</summary>
        Illuminance = 0,

        /// <summary>Unified Glare Rating of the luminaires for an observer at the point (normal lighting only).</summary>
        Ugr = 1,

        /// <summary>Glare rating RG of the luminaires for an observer at the point (outdoor lighting only).</summary>
        OutdoorGlare = 2,

        /// <summary>
        /// Made-up values for testing the pipeline (harness and unit tests only). The plugin never produces it, and
        /// everything that shows it says it is synthetic test data.
        /// </summary>
        SyntheticTest = 900

        // 1000–1011 were temporary acoustic quantities during the migration: never reuse those numbers.
    }
}
