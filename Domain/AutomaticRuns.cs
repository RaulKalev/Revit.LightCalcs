using System.Collections.Generic;

namespace LightCalcs.Domain
{
    /// <summary>
    /// Which calculations "Calculate automatically" may start: one for each state of an area's inputs. A run the user stopped, or
    /// one that failed, is not started again before something changes, and results that cannot be stored do not start runs forever.
    /// </summary>
    public class AutomaticRuns
    {
        private readonly Dictionary<string, string> _started = new Dictionary<string, string>();

        private static string Key(string areaId, CalculationMode mode) => areaId + "/" + mode;

        /// <summary>Whether an area with inputs of this <see cref="AreaFingerprint"/> has not been started yet.</summary>
        public bool MayStart(string areaId, CalculationMode mode, string fingerprint) =>
            !_started.TryGetValue(Key(areaId, mode), out string last) || last != fingerprint;

        /// <summary>A run with these inputs was started, by the user or by itself.</summary>
        public void Started(string areaId, CalculationMode mode, string fingerprint) => _started[Key(areaId, mode)] = fingerprint;

        /// <summary>The last run was ended because something changed, not by the user: the same inputs may run again.</summary>
        public void Superseded(string areaId, CalculationMode mode) => _started.Remove(Key(areaId, mode));

        public void Clear() => _started.Clear();
    }
}
