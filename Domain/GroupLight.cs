using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace LightCalcs.Domain
{
    /// <summary>
    /// What the luminaires of one <see cref="LightGroup"/> give alone at full light, reflections included. Light adds up, so any
    /// scene follows from these without a new calculation (<c>Compute.SceneMixer</c>). Kept only for jobs with groups.
    /// </summary>
    public class GroupLight
    {
        /// <summary>Empty for the luminaires in no group.</summary>
        public string GroupId { get; set; } = "";
        public List<string> Luminaires { get; set; } = new List<string>();

        /// <summary>Illuminance at each result's point, lx, with the job's maintenance factor.</summary>
        [JsonConverter(typeof(FloatArrayConverter))]
        public float[] Lux { get; set; }

        /// <summary>
        /// For UGR, <see cref="Views"/> numbers per point, as new: Σ L² ω / p² of the luminaires, and the reflected vertical
        /// illuminance at the eye. Null when the job has no UGR.
        /// </summary>
        [JsonConverter(typeof(FloatArrayConverter))]
        public float[] Glare { get; set; }
        [JsonConverter(typeof(FloatArrayConverter))]
        public float[] Veil { get; set; }

        /// <summary>One entry for each of the job's task area results, in their order: lx at the points of the task area, then at those around it, then at those of the background area.</summary>
        public List<GroupTaskLight> TaskAreas { get; set; } = new List<GroupTaskLight>();

        /// <summary>Viewing directions UGR is calculated for.</summary>
        public const int Views = 4;
    }

    public class GroupTaskLight
    {
        [JsonConverter(typeof(FloatArrayConverter))]
        public float[] Lux { get; set; }
    }

    /// <summary>Writes numbers as one text (base64 of 32-bit floats): a list with one number to a line would make the files many times larger.</summary>
    public class FloatArrayConverter : JsonConverter
    {
        public override bool CanConvert(Type type) => type == typeof(float[]);

        public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
        {
            var v = (float[])value;
            if (v == null) { writer.WriteNull(); return; }
            var bytes = new byte[v.Length * 4];
            Buffer.BlockCopy(v, 0, bytes, 0, bytes.Length);
            writer.WriteValue(Convert.ToBase64String(bytes));
        }

        public override object ReadJson(JsonReader reader, Type type, object existing, JsonSerializer serializer)
        {
            if (!(reader.Value is string text)) return null;
            byte[] bytes = Convert.FromBase64String(text);
            var v = new float[bytes.Length / 4];
            Buffer.BlockCopy(bytes, 0, v, 0, v.Length * 4);
            return v;
        }
    }
}
