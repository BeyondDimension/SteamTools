// <copyright file="SteamApps008.cs" company="Rick">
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

// Watt Toolkit adaptation of SAM.API/Wrappers/SteamApps008.cs.
// Call the existing typed delegate cache directly, without per-game argument arrays.
namespace SAM.API.Wrappers;

using System.Runtime.InteropServices;
using SAM.API.Interfaces;

/// <summary>Reads game and subscription status through the original SteamApps008 interface.</summary>
public class SteamApps008 : NativeWrapper<ISteamApps008>
{
    [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
    [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool AppStatus(IntPtr self, uint appId);

    [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
    [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool SubscriptionStatus(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
    private delegate IntPtr Language(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
    private delegate IntPtr NativeGetAppInstallDir(IntPtr self, uint appid, IntPtr pchFolder, uint cchFolderBufferSize);

    /// <summary>Checks the current account’s subscription to an app.</summary>
    /// <param name="appID">Steam application ID.</param>
    /// <returns>Whether the account owns this app.</returns>
    public bool IsSubscribedApp(uint appID) =>
        this.GetFunction<AppStatus>(this.Functions.IsSubscribedApp)(this.ObjectAddress, appID);

    /// <summary>Reads the current game language.</summary>
    /// <returns>Steam language identifier.</returns>
    public string GetCurrentGameLanguage() =>
        NativeStrings.PointerToString(this.GetFunction<Language>(this.Functions.GetCurrentGameLanguage)(this.ObjectAddress));

    /// <summary>Reads all available game languages.</summary>
    /// <returns>The original language list reported by Steam.</returns>
    public string GetAvailableGameLanguages() =>
        NativeStrings.PointerToString(this.GetFunction<Language>(this.Functions.GetAvailableGameLanguages)(this.ObjectAddress));

    /// <summary>Checks installation of a DLC.</summary>
    /// <param name="appid">Steam application ID.</param>
    /// <returns>Whether the DLC is installed.</returns>
    public bool IsDlcInstalled(uint appid) =>
        this.GetFunction<AppStatus>(this.Functions.IsDlcInstalled)(this.ObjectAddress, appid);

    /// <summary>Checks the local installation state.</summary>
    /// <param name="appid">Steam application ID.</param>
    /// <returns>Whether the app is installed.</returns>
    public bool IsAppInstalled(uint appid) =>
        this.GetFunction<AppStatus>(this.Functions.IsAppInstalled)(this.ObjectAddress, appid);

    /// <summary>Checks the current family sharing status.</summary>
    /// <returns>Whether access is through family sharing.</returns>
    public bool IsSubscribedFromFamilySharing() =>
        this.GetFunction<SubscriptionStatus>(this.Functions.IsSubscribedFromFamilySharing)(this.ObjectAddress);

    /// <summary>Checks the current free weekend status.</summary>
    /// <returns>Whether access is through a free weekend.</returns>
    public bool IsSubscribedFromFreeWeekend() =>
        this.GetFunction<SubscriptionStatus>(this.Functions.IsSubscribedFromFreeWeekend)(this.ObjectAddress);

    /// <summary>Reads the local installation directory.</summary>
    /// <param name="appID">Steam application ID.</param>
    /// <returns>The UTF-8 path or an empty string when no path was provided.</returns>
    public string GetAppInstallDir(uint appID)
    {
        var folder = Helpers.TakeMemory();
        this.GetFunction<NativeGetAppInstallDir>(this.Functions.GetAppInstallDir)(this.ObjectAddress, appID, folder, Helpers.MemoryBufferSize);
        return Helpers.MemoryToString(folder);
    }
}
