using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using LightCalcs.IO;

namespace LightCalcs.Revit
{
    /// <summary>What <see cref="ModelWatcher"/> looks for in a model.</summary>
    public class ModelInterest
    {
        public Document Document { get; set; }

        /// <summary>Elements of the model whose deletion matters.</summary>
        public HashSet<int> ElementIds { get; set; } = new HashSet<int>();

        /// <summary>The luminaires' category.</summary>
        public BuiltInCategory Category { get; set; }

        /// <summary>Whether what shapes a Revit room matters too.</summary>
        public bool Rooms { get; set; }
    }

    /// <summary>
    /// Tells when something the luminaire list depends on changes in the model, also by Undo or a synchronisation. It only looks at
    /// what kind of elements changed: reading them is left to the caller, in an API context of its own. Create and stop it in Revit's API context.
    /// </summary>
    public class ModelWatcher
    {
        private static readonly HashSet<int> RoomShapers = new HashSet<int>(new[]
        {
            BuiltInCategory.OST_Rooms, BuiltInCategory.OST_Walls, BuiltInCategory.OST_RoomSeparationLines, BuiltInCategory.OST_Columns,
            BuiltInCategory.OST_StructuralColumns, BuiltInCategory.OST_Levels
        }.Select(c => (int)c));

        private readonly Application _app;
        private readonly Func<ModelInterest> _interest;
        private readonly Action _changed;

        /// <param name="interest">Asked at every change; null = nothing is watched now.</param>
        public ModelWatcher(Application app, Func<ModelInterest> interest, Action changed)
        {
            _app = app;
            _interest = interest;
            _changed = changed;
            _app.DocumentChanged += OnDocumentChanged;
        }

        public void Stop() => _app.DocumentChanged -= OnDocumentChanged;

        private void OnDocumentChanged(object sender, DocumentChangedEventArgs e)
        {
            // Nothing thrown here may reach Revit: the user's own command is what is going on
            try
            {
                ModelInterest want = _interest();
                Document doc = e.GetDocument();
                if (want?.Document == null || doc == null || !doc.Equals(want.Document)) return;
                if (e.GetDeletedElementIds().Any(id => want.ElementIds.Contains(RevitCompat.GetIdValue(id))) ||
                    e.GetAddedElementIds().Concat(e.GetModifiedElementIds()).Any(id => Matters(doc.GetElement(id), want))) _changed();
            }
            catch (Exception ex)
            {
                FileLogger.Log($"Watching the model failed: {ex}");
            }
        }

        private static bool Matters(Element element, ModelInterest want)
        {
            if (element == null) return false;
            if (element is RevitLinkInstance || element is RevitLinkType) return true;
            if (element.Category == null) return false;
            int category = RevitCompat.GetIdValue(element.Category.Id);
            return category == (int)want.Category || want.Rooms && RoomShapers.Contains(category);
        }
    }
}
