using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace PrintingAgent
{
    public class StoredPrintDevice
    {
        public Guid DeviceId { get; set; }
        [JsonIgnore] public string DeviceCredential { get; set; }
        public string ProtectedDeviceCredential { get; set; }
        public int CompanyId { get; set; }
        public int BranchId { get; set; }
        public List<int> AllowedPrinterIds { get; set; } = new List<int>();
        public List<int> AllowedDepartmentIds { get; set; } = new List<int>();
        public bool ShouldSerializeDeviceCredential() => false;
    }

    /// <summary>DPAPI CurrentUser storage for the paired device credential.</summary>
    public static class DeviceCredentialStore
    {
        public static string DevicePath
        {
            get
            {
                var root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                return Path.Combine(root, "RestoHub", "PrintingAgent", "print-device.json");
            }
        }

        public static string ProtectText(string value)
        {
            var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null,
                DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(bytes);
        }

        public static string UnprotectText(string value)
        {
            try
            {
                var bytes = ProtectedData.Unprotect(Convert.FromBase64String(value), null,
                    DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(bytes);
            }
            catch { return null; }
        }

        public static void Save(PairPrintDeviceResponse paired)
        {
            Save(new StoredPrintDevice
            {
                DeviceId = paired.DeviceId,
                DeviceCredential = paired.DeviceCredential,
                CompanyId = paired.CompanyId,
                BranchId = paired.BranchId,
                AllowedPrinterIds = paired.AllowedPrinterIds ?? new List<int>(),
                AllowedDepartmentIds = paired.AllowedDepartmentIds ?? new List<int>()
            });
        }

        public static void Save(StoredPrintDevice device)
        {
            device.ProtectedDeviceCredential = string.IsNullOrEmpty(device.DeviceCredential)
                ? null : ProtectText(device.DeviceCredential);
            Directory.CreateDirectory(Path.GetDirectoryName(DevicePath));
            var temp = DevicePath + ".tmp";
            File.WriteAllText(temp, JsonConvert.SerializeObject(device, Formatting.Indented));
            if (File.Exists(DevicePath)) File.Replace(temp, DevicePath, null);
            else File.Move(temp, DevicePath);
        }

        public static StoredPrintDevice Load()
        {
            try
            {
                if (!File.Exists(DevicePath)) return null;
                var device = JsonConvert.DeserializeObject<StoredPrintDevice>(File.ReadAllText(DevicePath));
                if (device == null || device.DeviceId == Guid.Empty) return null;
                device.DeviceCredential = string.IsNullOrEmpty(device.ProtectedDeviceCredential)
                    ? null : UnprotectText(device.ProtectedDeviceCredential);
                return string.IsNullOrEmpty(device.DeviceCredential) ? null : device;
            }
            catch { return null; }
        }

        public static void Clear()
        {
            try { if (File.Exists(DevicePath)) File.Delete(DevicePath); } catch { }
        }
    }
}
