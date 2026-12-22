// <copyright file="SteamApps001.cs" company="Rick">
// Copyright (c) 2019 Rick (rick 'at' gibbed 'dot' us)
// </copyright>

/* Copyright (c) 2019 Rick (rick 'at' gibbed 'dot' us)
 *
 * This software is provided 'as-is', without any express or implied
 * warranty. In no event will the authors be held liable for any damages
 * arising from the use of this software.
 *
 * Permission is granted to anyone to use this software for any purpose,
 * including commercial applications, and to alter it and redistribute it
 * freely, subject to the following restrictions:
 *
 * 1. The origin of this software must not be misrepresented; you must not
 *    claim that you wrote the original software. If you use this software
 *    in a product, an acknowledgment in the product documentation would
 *    be appreciated but is not required.
 *
 * 2. Altered source versions must be plainly marked as such, and must not
 *    be misrepresented as being the original software.
 *
 * 3. This notice may not be removed or altered from any source
 *    distribution.
 */

// Watt Toolkit adaptation of SAM.API/Wrappers/SteamApps001.cs.
// Call the existing typed delegate cache directly, without per-game argument arrays.
namespace SAM.API.Wrappers;

using System.Runtime.InteropServices;
using System.Text;
using SAM.API.Interfaces;

/// <summary>Looks up app metadata through the original SteamApps001 interface.</summary>
public class SteamApps001 : NativeWrapper<ISteamApps001>
{
    [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
    private delegate int NativeGetAppData(IntPtr self, uint appId, IntPtr key, IntPtr value, int valueLength);

    /// <summary>Reads a UTF-8 property without allocating a native output buffer per lookup.</summary>
    /// <param name="appId">Steam application ID.</param>
    /// <param name="key">Property name.</param>
    /// <returns>The exact property value, or null when Steam reports no value.</returns>
    public unsafe string GetAppData(uint appId, string key)
    {
        // All owned games need a type lookup. Keep the key in static UTF-8 data.
        if (key == "type")
        {
            fixed (byte* typeKey = "type\0"u8)
            {
                return this.ReadValue(appId, (IntPtr)typeKey);
            }
        }

        using var handle = NativeStrings.StringToStringHandle(key);
        return this.ReadValue(appId, handle.Handle);
    }

    private unsafe string ReadValue(uint appId, IntPtr key)
    {
        const int capacity = 1024;
        byte* buffer = stackalloc byte[capacity];
        var bytes = new Span<byte>(buffer, capacity);
        bytes.Clear();
        var lookup = this.GetFunction<NativeGetAppData>(this.Functions.GetAppData);
        if (lookup(this.ObjectAddress, appId, key, (IntPtr)buffer, capacity) == 0)
        {
            return null!;
        }

        // Stop at the first terminator, even if the native size includes it.
        int end = bytes.IndexOf((byte)0);
        ReadOnlySpan<byte> value = end < 0 ? bytes : bytes[..end];
        if (value.SequenceEqual("game"u8))
        {
            return "game";
        }

        if (value.SequenceEqual("Game"u8))
        {
            return "Game";
        }

        if (value.SequenceEqual("dlc"u8))
        {
            return "dlc";
        }

        if (value.SequenceEqual("DLC"u8))
        {
            return "DLC";
        }

        return Encoding.UTF8.GetString(value);
    }
}
