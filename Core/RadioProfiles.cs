using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;

namespace DatvTx.Core
{
    /// <summary>
    /// A saved radio: every setting in the Hardware / Pluto / Lime-HackRF / Muntjac / ESP32 categories, under a name.
    /// The active radio's values live in the normal AppSettings properties (so all the existing code keeps working);
    /// switching radio copies a profile's values in, editing copies them back.
    /// </summary>
    public class RadioProfile
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";
        public Dictionary<string, JToken> Values { get; set; } = new Dictionary<string, JToken>();
        public override string ToString() { return Name; }
    }

    public static class RadioProfiles
    {
        /// <summary>True for the Settings categories that belong to a radio rather than to the station.</summary>
        public static bool IsRadioCategory(string category)
        {
            if (string.IsNullOrEmpty(category)) return false;
            return category.StartsWith("2 ", StringComparison.Ordinal) || category.StartsWith("3", StringComparison.Ordinal);
        }

        public static IEnumerable<PropertyInfo> RadioProperties()
        {
            return typeof(AppSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanRead && p.CanWrite)
                .Where(p => { var c = p.GetCustomAttribute<CategoryAttribute>(); return c != null && IsRadioCategory(c.Category); });
        }

        /// <summary>Copies the radio settings out of <paramref name="s"/> into <paramref name="r"/>.</summary>
        public static void Capture(AppSettings s, RadioProfile r)
        {
            var v = new Dictionary<string, JToken>();
            foreach (var p in RadioProperties())
            {
                object val = p.GetValue(s);
                v[p.Name] = val == null ? JValue.CreateNull() : (p.PropertyType.IsEnum ? new JValue(val.ToString()) : JToken.FromObject(val));
            }
            r.Values = v;
        }

        /// <summary>Copies a profile's radio settings into <paramref name="s"/> (anything the profile lacks is left alone).</summary>
        public static void Apply(RadioProfile r, AppSettings s)
        {
            if (r == null || r.Values == null) return;
            foreach (var p in RadioProperties())
            {
                JToken t;
                if (!r.Values.TryGetValue(p.Name, out t) || t == null) continue;
                try
                {
                    object val = p.PropertyType.IsEnum ? Enum.Parse(p.PropertyType, t.ToString(), true) : t.ToObject(p.PropertyType);
                    p.SetValue(s, val);
                }
                catch { }
            }
        }

        /// <summary>A plain description of the radio a settings object points at, e.g. "Pluto F5OEO MQTT 192.168.1.90".</summary>
        public static string Describe(AppSettings s)
        {
            switch (s.Hardware)
            {
                case HardwareType.PlutoF5oeoMqtt: return "Pluto F5OEO MQTT " + s.PlutoIp;
                case HardwareType.PlutoTezuka: return "Pluto Tezuka " + s.PlutoIp;
                case HardwareType.Pluto0303: return "Pluto 0303 " + s.PlutoIp;
                case HardwareType.PlutoLegacyUdp: return "Pluto F5OEO (UDP) " + s.PlutoIp;
                case HardwareType.PlutoStock: return "Pluto standard firmware " + s.PlutoIp;
                case HardwareType.LimeSdr: return "LimeSDR Mini (USB)";
                case HardwareType.HackRf: return "HackRF One (USB)";
                case HardwareType.Muntjac: return "BATC Muntjac " + (string.IsNullOrWhiteSpace(s.MuntjacPort) ? "(USB)" : s.MuntjacPort);
                case HardwareType.Esp32Datv: return "ESP32-C3 DATV " + (string.IsNullOrWhiteSpace(s.Esp32Port) ? "(USB)" : s.Esp32Port);
                case HardwareType.LocalTest: return "Local test " + s.LocalTestUrl;
                default: return s.Hardware.ToString();
            }
        }

        public static string Describe(RadioProfile r)
        {
            var tmp = new AppSettings();
            Apply(r, tmp);
            return Describe(tmp);
        }

        /// <summary>Makes sure there is at least one radio and an active one (first run: the current settings become "Radio 1").</summary>
        public static void Ensure(AppSettings s)
        {
            if (s.Radios == null) s.Radios = new List<RadioProfile>();
            if (s.Radios.Count == 0)
            {
                var r = new RadioProfile { Name = Describe(s) };
                Capture(s, r);
                s.Radios.Add(r);
                s.ActiveRadioId = r.Id;
            }
            if (Find(s, s.ActiveRadioId) == null) s.ActiveRadioId = s.Radios[0].Id;
        }

        public static RadioProfile Find(AppSettings s, string id)
        {
            if (s.Radios == null || string.IsNullOrEmpty(id)) return null;
            return s.Radios.FirstOrDefault(r => r != null && r.Id == id);
        }

        public static RadioProfile Active(AppSettings s) { Ensure(s); return Find(s, s.ActiveRadioId); }

        /// <summary>Switches the active radio: the current values are kept in the old profile, the new one's are applied.</summary>
        public static void Use(AppSettings s, RadioProfile r)
        {
            var old = Active(s);
            if (old != null) Capture(s, old);
            Apply(r, s);
            s.ActiveRadioId = r.Id;
        }
    }

    /// <summary>Shows only some Settings categories in a PropertyGrid (radio settings, or everything else).</summary>
    public sealed class CategoryView : CustomTypeDescriptor
    {
        private readonly Func<string, bool> _keep;
        public CategoryView(object target, Func<string, bool> keep)
            : base(TypeDescriptor.GetProvider(target).GetTypeDescriptor(target)) { _keep = keep; }

        public override PropertyDescriptorCollection GetProperties() { return Filter(base.GetProperties()); }
        public override PropertyDescriptorCollection GetProperties(Attribute[] attributes) { return Filter(base.GetProperties(attributes)); }

        private PropertyDescriptorCollection Filter(PropertyDescriptorCollection all)
        {
            var list = new List<PropertyDescriptor>();
            foreach (PropertyDescriptor p in all) if (_keep(p.Category)) list.Add(p);
            return new PropertyDescriptorCollection(list.ToArray(), true);
        }
    }
}
