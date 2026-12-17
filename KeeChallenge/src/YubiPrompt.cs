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
using System.Drawing;
using System.Windows.Forms;

namespace KeeChallenge
{
    public partial class YubiPrompt : Form
    {
        public YubiPrompt() : this(null) { }

        /// <param name="reason">Non-sensitive reason the device could not be used, shown under the heading.</param>
        public YubiPrompt(string reason)
        {
            InitializeComponent();

            Icon = Icon.FromHandle(Properties.Resources.yubikey.GetHicon());

            RecoveryMode = false;
            Reason = reason;

            if (!string.IsNullOrEmpty(reason))
            {
                // Grow the dialog to fit a wrapped reason; move the buttons down by the same amount.
                int before = promptLabel.PreferredHeight;
                promptLabel.Left = 12;
                promptLabel.MaximumSize = new Size(ClientSize.Width - 24, 0);
                promptLabel.Text = "Unable to connect to YubiKey." + Environment.NewLine + reason;
                int delta = promptLabel.GetPreferredSize(new Size(ClientSize.Width - 24, 0)).Height - before + 6;
                if (delta > 0)
                {
                    foreach (Control c in new Control[] { OKButton, CancelButton1, RecoveryButton }) c.Top += delta;
                    ClientSize = new Size(ClientSize.Width, ClientSize.Height + delta);
                }
            }
        }

        /// <summary>The reason shown to the user, or null.</summary>
        public string Reason
        {
            get;
            private set;
        }

        public bool RecoveryMode
        {
            get;
            private set;
        }

        private void RecoveryButton_Click(object sender, EventArgs e)
        {
            RecoveryMode = true;
            this.Close();
        }
    }
}
