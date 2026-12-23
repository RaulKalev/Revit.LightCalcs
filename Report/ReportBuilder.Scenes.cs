using System;
using System.Linq;
using System.Threading;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Visualization;

namespace LightCalcs.Report
{
    /// <summary>The 3D pictures of the report.</summary>
    public static partial class ReportBuilder
    {
        /// <summary>
        /// The area's rooms with the light on their surfaces, or null when they cannot be shown; <paramref name="problem"/> then
        /// says why (empty for a result without lux, such as test data, which has no 3D view).
        /// </summary>
        static SurfaceScene SceneOf(AreaAnalysis a, ReportText t, CancellationToken token, out string problem)
        {
            problem = "";
            if (a.IsSynthetic || !a.Area.Output.Has(ResultQuantity.Illuminance)) return null;
            try
            {
                return SurfaceSceneBuilder.ForJob(a.Area.Input, token);
            }
            catch (InvalidOperationException e)
            {
                problem = string.Format(t.NoScene, e.Message);
                return null;
            }
        }

        /// <summary>Two pictures of a scene: how it looks, and the illuminance in colours.</summary>
        static void AddScene(Blocks b, SurfaceScene scene, CalculationJobOutput output, int room, ReportText t)
        {
            const double aspect = 1.6;
            float height = room >= 0 ? 0.3f : 0.36f;       // a room's two pictures and its calculation objects go on one page
            SurfaceScene shown = room >= 0 ? scene.ForRoom(room) : scene;
            SceneCamera above = SceneCamera.Overview(shown, aspect);
            // Emergency lighting is mostly dark from within; its rooms are shown from above
            SceneCamera within = room >= 0 && scene.HasReflections ? SceneCamera.Inside(scene, room) : null;
            bool outdoors = En12464Part2.Applies(output);
            string light = outdoors ? t.SceneOutdoorNote : scene.HasReflections ? t.SceneLightNote : t.SceneDirectNote;
            b.Add(new SceneBlock
            {
                Scene = within != null ? scene : shown, Camera = within ?? above, Aspect = aspect, MaxHeightFraction = height, Style = new SceneStyle { Shading = SceneShading.Light },
                Caption = (outdoors ? t.SceneOutdoors : within != null ? t.SceneInside : t.SceneAbove) + " " + light
            });
            PlanPicture picture = PlanPicture.Of(output, ResultQuantity.Illuminance, null, room >= 0 ? room : (int?)null);
            b.Add(new SceneBlock
            {
                Scene = shown, Camera = above, Aspect = aspect, MaxHeightFraction = height, Style = new SceneStyle { Shading = SceneShading.FalseColours, Plane = ScenePlane.Of(shown, picture) },
                Caption = outdoors ? t.SceneOutdoorColours : t.SceneColours, LegendTitle = ReportText.ModeShort(ResultQuantity.Illuminance), Legend = FalseColourScale.Standard.Legend(shown.Values().Concat(picture.Surfaces.SelectMany(s => new[] { s.Min, s.Max })))
            });
        }
    }
}
