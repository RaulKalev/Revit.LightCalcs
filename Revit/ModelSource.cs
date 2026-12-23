using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;

namespace LightCalcs.Revit
{
    /// <summary>
    /// The open model or one of its Revit links, with the way from its coordinates to the open model's. A link inside a link is
    /// not listed. Use on the Revit API thread.
    /// </summary>
    internal class ModelSource
    {
        /// <summary>Null for a link that is not loaded.</summary>
        public Document Doc { get; private set; }
        public Transform ToHost { get; private set; } = Transform.Identity;

        /// <summary>The link instance's unique id; empty for the open model.</summary>
        public string LinkUniqueId { get; private set; } = "";

        /// <summary>The linked model's title; empty for the open model.</summary>
        public string Name { get; private set; } = "";

        public bool IsLoaded => Doc != null;
        public bool IsLink => LinkUniqueId.Length > 0;

        /// <summary>The open model first, then every link instance, loaded or not.</summary>
        public static List<ModelSource> All(Document host)
        {
            var all = new List<ModelSource> { new ModelSource { Doc = host } };
            using (var collector = new FilteredElementCollector(host))
                foreach (RevitLinkInstance link in collector.OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
                {
                    Document doc = link.GetLinkDocument();
                    all.Add(new ModelSource
                    {
                        Doc = doc, ToHost = doc == null ? Transform.Identity : link.GetTotalTransform(), LinkUniqueId = link.UniqueId,
                        Name = doc?.Title ?? Path.GetFileNameWithoutExtension(host.GetElement(link.GetTypeId())?.Name ?? link.Name)
                    });
                }
            return all;
        }
    }
}
