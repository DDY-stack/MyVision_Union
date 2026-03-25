using RJCP.IO.Ports;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Media3D;

namespace MyLibrary0
{
    public class SerialCommunicator
    {
        public SerialCommunicator() { }
        public bool Send(string PortName,int Baud, byte[] data)
        {
            try
            {
                var sp = new SerialPortStream(PortName, Baud);
                sp.Open();
                sp.Write(data, 0, data.Length);
                var n = sp.BytesToRead;
                byte[] buf = new byte[n];
                sp.Read(buf, 0, n);
                sp.Close();
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
                return false;
            }
        }
    }
}
