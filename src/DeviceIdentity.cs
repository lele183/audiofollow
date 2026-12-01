using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace AudioFollow
{
    public static class DeviceIdentity
    {
        static readonly PropertyKey ContainerIdKey = new PropertyKey(new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), 2);
        const string BluetoothHandsFree = @"BTHENUM\{0000111E-0000-1000-8000-00805F9B34FB}";
        const string BluetoothHeadset = @"BTHENUM\{00001108-0000-1000-8000-00805F9B34FB}";
        const string BluetoothMedia = @"BTHENUM\{0000110B-0000-1000-8000-00805F9B34FB}";

        public static bool Same(string left, string right)
        { return !string.IsNullOrEmpty(left) && !string.IsNullOrEmpty(right) && string.Equals(left, right, StringComparison.OrdinalIgnoreCase); }
        public static bool ValidContainer(string value)
        { Guid id; return Guid.TryParse(value, out id) && id != Guid.Empty && id != new Guid("00000000-0000-0000-ffff-ffffffffffff"); }

        public static void Enrich(Endpoint endpoint)
        {
            uint node;
            string endpointNode = string.IsNullOrEmpty(endpoint.Id) ? null : @"SWD\MMDEVAPI\" + endpoint.Id;
            if (!Locate(endpoint.InstanceId, out node) &&
                (Same(endpoint.InstanceId, endpointNode) || !Locate(endpointNode, out node))) return;
            string analogNode = null;
            bool handsFree = false, media = false;
            for (int depth = 0; depth < 24; depth++)
            {
                var text = new StringBuilder(512);
                if (CM_Get_Device_IDW(node, text, text.Capacity, 0) != 0) break;
                string id = text.ToString();
                string upper = id.ToUpperInvariant();
                if (upper.StartsWith(@"BTHENUM\", StringComparison.Ordinal) ||
                    upper.StartsWith(@"BTHHFENUM\", StringComparison.Ordinal))
                {
                    if (endpoint.Transport == null)
                    {
                        endpoint.Transport = "Bluetooth";
                        endpoint.TransportInstanceId = id;
                    }
                    handsFree |= upper.StartsWith(@"BTHHFENUM\", StringComparison.Ordinal) ||
                        upper.StartsWith(BluetoothHandsFree, StringComparison.Ordinal) ||
                        upper.StartsWith(BluetoothHeadset, StringComparison.Ordinal);
                    media |= upper.StartsWith(BluetoothMedia, StringComparison.Ordinal);
                }
                else if (upper.StartsWith(@"BTHLEDEVICE\", StringComparison.Ordinal) ||
                    upper.StartsWith(@"BTHLE\", StringComparison.Ordinal))
                {
                    if (endpoint.Transport == null)
                    {
                        endpoint.Transport = "BluetoothLE";
                        endpoint.TransportInstanceId = id;
                    }
                    break;
                }
                else if (upper.StartsWith(@"USB\VID_", StringComparison.Ordinal))
                {
                    if (endpoint.Transport == null)
                    {
                        endpoint.Transport = "USB";
                        endpoint.TransportInstanceId = id;
                        if (!ValidContainer(endpoint.ContainerId))
                        {
                            var key = ContainerIdKey;
                            uint type, size = 16;
                            var data = new byte[16];
                            if (CM_Get_DevNode_PropertyW(node, ref key, out type, data, ref size, 0) == 0 &&
                                type == 13 && size == 16)
                                endpoint.ContainerId = new Guid(data).ToString();
                        }
                    }
                    break;
                }
                else if (analogNode == null && (endpoint.FormFactor == 3 || endpoint.FormFactor == 5) &&
                    (upper.StartsWith(@"HDAUDIO\FUNC_01&", StringComparison.Ordinal) ||
                     upper.StartsWith(@"INTELAUDIO\FUNC_01&", StringComparison.Ordinal)))
                    analogNode = id;

                uint parent;
                if (CM_Get_Parent(out parent, node, 0) != 0) break;
                node = parent;
            }
            if (endpoint.Transport == null && analogNode != null)
            {
                endpoint.Transport = "Analog";
                endpoint.TransportInstanceId = analogNode;
            }
            if (endpoint.Flow == 0 && endpoint.Transport == "Bluetooth")
            {
                endpoint.HasHandsFreeAncestry = handsFree;
                endpoint.HasMediaAncestry = media;
            }
        }

        internal static void ConfirmHandsFree(List<Endpoint> endpoints)
        {
            foreach (Endpoint endpoint in endpoints)
                endpoint.HandsFree = endpoint.HasHandsFreeAncestry && !endpoint.HasMediaAncestry && ValidContainer(endpoint.ContainerId) &&
                    endpoints.Any(other => other.Active && other.HasMediaAncestry && !other.HasHandsFreeAncestry &&
                        !Same(other.Id, endpoint.Id) && Same(other.ContainerId, endpoint.ContainerId));
        }

        static bool Locate(string instance, out uint node)
        {
            node = 0;
            return !string.IsNullOrEmpty(instance) &&
                (CM_Locate_DevNodeW(out node, instance, 0) == 0 || CM_Locate_DevNodeW(out node, instance, 1) == 0);
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
        [DllImport("cfgmgr32.dll")] static extern uint CM_Get_Parent(out uint parent, uint node, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern uint CM_Get_Device_IDW(uint node, StringBuilder buffer, int length, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern uint CM_Get_DevNode_PropertyW(uint node, ref PropertyKey key, out uint type, byte[] data, ref uint size, uint flags);
    }
}
