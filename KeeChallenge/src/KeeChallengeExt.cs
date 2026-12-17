/* KeeChallenge--Provides Yubikey challenge-response capability to Keepass
*  Copyright (C) 2014  Ben Rush
*  
*  This program is free software; you can redistribute it and/or
*  modify it under the terms of the GNU General Public License
*  as published by the Free Software Foundation; either version 3
*  of the License, or (at your option) any later version.
*  
*  This program is distributed in the hope that it will be useful,
*  but WITHOUT ANY WARRANTY; without even the implied warranty of
*  MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
*  GNU General Public License for more details.
*  
*  You should have received a copy of the GNU General Public License
*  along with this program; if not, write to the Free Software
*  Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston, MA  02110-1301, USA.
*/

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

using KeePass.Plugins;
using KeePassLib.Utility;

namespace KeeChallenge
{
    public sealed class KeeChallengeExt : Plugin
    {
        private IPluginHost m_host = null;
        private KeeChallengeProv m_prov = null;

        private ToolStripMenuItem m_MenuItem = null;
        private ToolStripMenuItem m_YubiSlot1 = null;
        private ToolStripMenuItem m_YubiSlot2 = null;
        private ToolStripSeparator m_Separator = null;
        private bool m_updateFeedSigningConfigured = false;

        public override String UpdateUrl
        {
            get { return m_updateFeedSigningConfigured ? UpdateFeedSecurity.UpdateFeedUrl : string.Empty; }
        }

        public IPluginHost Host
        {
            get { return m_host; }
        }

        public override bool Initialize(IPluginHost host)
        {
            if (m_host != null) { Terminate(); }

            if (host == null) return false;

            // Refuse before touching the host: nothing is registered on an unsupported KeePass.
            Version hostVersion = HostVersionSource();
            if (!IsSupportedHost(hostVersion))
            {
                MessageService.ShowWarning(
                    "KeeChallenge requires KeePass " + MinimumHostVersion + " or later and has not been loaded." +
                    (hostVersion == null ? string.Empty : " This is KeePass " + hostVersion + "."),
                    "Update KeePass, or reinstall KeeChallenge 2.0.9. Your databases have not been changed.");
                return false;
            }

            return Register(host);
        }

        internal static readonly Version MinimumHostVersion = new Version(2, 61);

        /// <summary>Version of the running KeePass. Replaceable only so tests can simulate other hosts.</summary>
        internal static Func<Version> HostVersionSource = GetHostVersion;

        // The assembly version, not PwDefs.FileVersion64: that field's kind is not stable across releases.
        internal static Version GetHostVersion()
        {
            return typeof(Plugin).Assembly.GetName().Version;
        }

        internal static bool IsSupportedHost(Version version)
        {
            return version != null && version >= MinimumHostVersion;
        }

        // Separate and never inlined, so an older KeePass that lacks an API used here still gets
        // the version message above instead of a load failure.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool Register(IPluginHost host)
        {
            m_host = host;

            int slot = Properties.Settings.Default.YubikeySlot - 1;  //Important: for readability, the slot settings are not zero based. We must account for this during read/save
            YubiSlot yubiSlot = YubiSlot.SLOT2;
            if (Enum.IsDefined(typeof(YubiSlot),slot))
                yubiSlot = (YubiSlot)slot;

            ToolStripItemCollection tsMenu = m_host.MainWindow.ToolsMenu.DropDownItems;
            m_Separator = new ToolStripSeparator();
            tsMenu.Add(m_Separator);

            m_YubiSlot1 = new ToolStripMenuItem();
            m_YubiSlot1.Name = "Slot1";
            m_YubiSlot1.Text = "Slot 1";
            m_YubiSlot1.CheckOnClick = true;
            m_YubiSlot1.Checked = yubiSlot == YubiSlot.SLOT1;
            m_YubiSlot1.Click += (s, e) => { m_YubiSlot2.Checked = false; m_prov.YubikeySlot = YubiSlot.SLOT1; };
            
            m_YubiSlot2 = new ToolStripMenuItem();
            m_YubiSlot2.Name = "Slot2";
            m_YubiSlot2.Text = "Slot 2";
            m_YubiSlot2.CheckOnClick = true;
            m_YubiSlot2.Checked = yubiSlot == YubiSlot.SLOT2;
            m_YubiSlot2.Click += (s, e) => { m_YubiSlot1.Checked = false; m_prov.YubikeySlot = YubiSlot.SLOT2; };

            m_MenuItem = new ToolStripMenuItem();
            m_MenuItem.Text = "KeeChallenge Settings";
            m_MenuItem.DropDownItems.AddRange(new ToolStripItem[] { m_YubiSlot1, m_YubiSlot2 });
            
            tsMenu.Add(m_MenuItem);

            m_prov = new KeeChallengeProv();
            m_prov.YubikeySlot = yubiSlot;
            m_host.KeyProviderPool.Add(m_prov);

            // Informational only: earlier releases shipped native DLL folders beside the plugin.
            // Nothing loads them any more; tell the user they can be deleted.
            try
            {
                IList<string> legacy = FindLegacyNativeFolders(Path.GetDirectoryName(typeof(KeeChallengeExt).Assembly.Location));
                if (legacy.Count > 0)
                {
                    MessageService.ShowInfo(
                        "KeeChallenge no longer uses the native DLL folders that earlier versions installed beside it. " +
                        "You can delete them:" + Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, legacy));
                }
            }
            catch (Exception ex)
            {
                Diagnostics.TraceException("Legacy native folder check failed.", ex);
            }

            // Configure signed update-feed verification AFTER the key provider is registered.
            // Any failure here (including missing KeePass APIs on older hosts) must never prevent
            // the key provider from registering, otherwise unlock dialogs treat the provider
            // name as a key file path.
            try
            {
                string updateFeedError;
                m_updateFeedSigningConfigured = UpdateFeedSecurity.TryConfigure(out updateFeedError);
                if (!m_updateFeedSigningConfigured)
                {
                    MessageService.ShowWarning(
                        "Signed update-feed verification could not be configured. " +
                        "KeeChallenge automatic update checks are disabled until this is fixed." +
                        Environment.NewLine + Environment.NewLine + updateFeedError);
                }
            }
            catch (Exception ex)
            {
                m_updateFeedSigningConfigured = false;
                Diagnostics.TraceException("Signed update-feed configuration threw during plugin Initialize.", ex);
            }

            return true;
        }

        /// <summary>Returns the 32bit/64bit folders beside the plugin that still hold the retired ykpers library.</summary>
        internal static IList<string> FindLegacyNativeFolders(string pluginDirectory)
        {
            List<string> found = new List<string>();
            if (string.IsNullOrEmpty(pluginDirectory)) return found;
            foreach (string name in new[] { "32bit", "64bit" })
            {
                string folder = Path.Combine(pluginDirectory, name);
                if (File.Exists(Path.Combine(folder, "libykpers-1-1.dll"))) found.Add(folder);
            }
            return found;
        }

        public override void Terminate()
        {           
            if (m_host != null)
            {
                m_host.KeyProviderPool.Remove(m_prov);
                if (m_YubiSlot1.Checked)
                    Properties.Settings.Default.YubikeySlot = 1;
                else if (m_YubiSlot2.Checked)
                    Properties.Settings.Default.YubikeySlot = 2;
                
                Properties.Settings.Default.Save();

                ToolStripItemCollection tsMenu = m_host.MainWindow.ToolsMenu.DropDownItems;
                tsMenu.Remove(m_MenuItem);
                tsMenu.Remove(m_Separator);

                m_prov = null;
                m_host = null;
                m_updateFeedSigningConfigured = false;
            }
        }
    }
}
