using HidSharp;

namespace DualSenseBatteryMonitor.Components.Helpers
{
    //A controller that is paired over Bluetooth and plugged in with a cable shows up as 2 HID devices
    //Both report the same MAC address, which is used to only keep one of them
    internal class ControllerIdentityHelper
    {
        private const byte PairingInfoReportId = 0x09; //contains the MAC address in bytes 1-6, in reverse order
        private const int MacAddressLength = 6;
        private const string BluetoothHidServiceId = "00001124-0000-1000-8000-00805f9b34fb";

        private readonly Dictionary<string, string> macByPath = new Dictionary<string, string>();

        public List<HidDevice> RemoveDuplicates(List<HidDevice> devices)
        {
            //a path can be reused by another controller (same USB port), so forget the ones that are gone
            HashSet<string> currentPaths = devices.Select(d => d.DevicePath).ToHashSet();
            foreach (string path in macByPath.Keys.Where(p => !currentPaths.Contains(p)).ToList())
            {
                macByPath.Remove(path);
            }

            if (devices.Count < 2) return devices;

            //prefer USB, as that is the connection that charges the controller
            return devices.GroupBy(GetIdentity).Select(g => g.OrderBy(IsBluetooth).First()).ToList();
        }

        private static bool IsBluetooth(HidDevice device)
        {
            return device.DevicePath.Contains(BluetoothHidServiceId, StringComparison.OrdinalIgnoreCase);
        }

        private string GetIdentity(HidDevice device)
        {
            string path = device.DevicePath;
            if (macByPath.TryGetValue(path, out string? cached)) return cached;

            try
            {
                string mac = ReadMacAddress(device);
                macByPath[path] = mac;
                return mac;
            }
            catch (Exception e)
            {
                //unknown, so treat it as a separate controller
                App.WriteLog("ControllerIdentityHelper | GetIdentity() | Exception - " + e);
                return path;
            }
        }

        private static string ReadMacAddress(HidDevice device)
        {
            using HidStream stream = device.Open();
            byte[] buffer = new byte[device.GetMaxFeatureReportLength()];
            buffer[0] = PairingInfoReportId;
            stream.GetFeature(buffer);

            byte[] mac = buffer.Skip(1).Take(MacAddressLength).ToArray();
            if (mac.All(b => b == 0)) throw new InvalidOperationException("Controller returned an empty MAC address");
            return Convert.ToHexString(mac);
        }
    }
}
