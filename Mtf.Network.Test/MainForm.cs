using Mtf.Cryptography.AsymmetricCiphers;
using Mtf.Cryptography.Interfaces;
using Mtf.Cryptography.KeyGenerators;
using Mtf.Cryptography.KeyLoaders;
using Mtf.Cryptography.SymmetricCiphers;
using Mtf.MessageBoxes;
using Mtf.Network.Enums;
using Mtf.Network.EventArg;
using Mtf.Network.Models;
using Mtf.Network.Services;
using System;
using System.Drawing;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Mtf.Network.Test
{
    public partial class MainForm : Form
    {
        private Server server;
        private Client client;
        private Client client2;
        private FtpClient ftpClient;
        private TelnetClient telnetClient;
        private SmtpClient smtpClient;
        private Pop3Client pop3Client;
        private VncServer vncServer;
        private VncClient vncClient;

        private static readonly string ReceivedFilesRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ReceivedFiles");

        private const string FileSigningKeyPath = "file_signing_key.xml";
        private const string FileSigningPublicKeyPath = "file_signing_public_key.xml";
        private const string TlsCertificatePath = "tls_test_server.pfx";
        private const string TlsCertificatePassword = "test";

        private X509Certificate2 tlsCertificate;

        public MainForm()
        {
            InitializeComponent();
            cbFtpCommands.SelectedIndex = 0;
            cbSmtpCommands.SelectedIndex = 0;
            cbPop3Commands.SelectedIndex = 0;
        }

        private void BtnStartServer_Click(object sender, EventArgs e)
        {
            try
            {
                if (server == null)
                {
                    if (!File.Exists("key.xml"))
                    {
                        GenerateKeyFiles("key.xml", "public_key.xml");
                    }
                    var ciphers = chkUseEncrypt.Checked ? new ICipher[] { new CaesarCipher(1), new RsaCipher("key.xml", true) } : Array.Empty<ICipher>();
                    server = new Server(listenerPort: (ushort)nudServerListeningPort.Value, ciphers: ciphers)
                    {
                        ReceivedFilesDirectory = Path.Combine(ReceivedFilesRoot, "Server"),
                        TrustedFileSigners = GetTrustedFileSigners(),
                        TlsCertificate = chkServerUseTls.Checked ? GetTlsCertificate() : null
                    };
                    server.ErrorOccurred += Server_ErrorOccurred;
                    server.DataArrived += DataArrivedEventHandler;
                    server.FileReceived += (s, args) => AppendFileReceived(rtbServerReceivedMessages, args);
                    server.Start();
                    lblServer.Text = server.ToString();
                    btnStopServer.Enabled = true;
                    btnStartServer.Enabled = false;
                }
            }
            catch (Exception ex)
            {
                ErrorBox.Show(ex);
            }
        }

        private void Server_ErrorOccurred(object sender, ExceptionEventArgs e)
        {
            ErrorBox.Show(e.Exception);
        }

        private async void DataArrivedEventHandler(object sender, DataArrivedEventArgs e)
        {
            string text = null;
            Invoke((Action)(() =>
            {
                rtbServerReceivedMessages.AppendText($"{server?.Encoding.GetString(e.Data)}");
                text = rtbSendToClient.Text;
            }));

            await SendtoClient(e.Socket, text);

            Invoke((Action)(() =>
            {
                rtbSendToClient.Text = String.Empty;
            }));
        }

        private async Task SendtoClient(Socket socket, string text)
        {
            if (server != null)
            {
                await Task.Delay(50);
                server.SendMessageToClient(socket, text);
            }
        }

        private void BtnStopServer_Click(object sender, EventArgs e)
        {
            if (server != null)
            {
                server.Stop();
                server.Dispose();
                server = null;
                btnStopServer.Enabled = true;
                btnStartServer.Enabled = true;
            }
        }

        private async void BtnSendToClient_Click(object sender, EventArgs e)
        {
            await SendToAllClient();
        }

        private async Task SendToAllClient()
        {
            if (server != null)
            {
                await Task.Delay(50);
                server.SendMessageToAllClients(rtbSendToClient.Text);
                rtbSendToClient.Text = String.Empty;
            }
        }

        private void BtnSendToServer_Click(object sender, EventArgs e)
        {
            try
            {
                GetConnectedClient().Send(rtbClientSend.Text);
                rtbClientSend.Text = String.Empty;
            }
            catch (Exception ex)
            {
                ErrorBox.Show(ex);
            }
        }


        private void BtnSendToServer2_Click(object sender, EventArgs e)
        {
            try
            {
                GetConnectedClient2().Send(rtbClientSend2.Text);
                rtbClientSend2.Text = String.Empty;
            }
            catch (Exception ex)
            {
                ErrorBox.Show(ex);
            }
        }

        private Client GetConnectedClient()
        {
            if (client == null)
            {
                client = CreateClient(tbServerAddress.Text, nudServerPort, chkClientUseEnrypt, "Client1", rtbClientReceived);
                client.DataArrived += ClientDataArrivedEventHandler;
            }
            ApplyTls(client, chkClientUseTls);
            client.Connect();
            return client;
        }

        private Client GetConnectedClient2()
        {
            if (client2 == null)
            {
                client2 = CreateClient(tbServerAddress2.Text, nudServerPort2, chkClientUseEnrypt2, "Client2", rtbClientReceived2);
                client2.DataArrived += ClientDataArrivedEventHandler2;
            }
            ApplyTls(client2, chkClientUseTls2);
            client2.Connect();
            return client2;
        }

        private Client CreateClient(string serverAddress, NumericUpDown port, CheckBox useEncrypt, string name, RichTextBox output)
        {
            var ciphers = useEncrypt.Checked ? new ICipher[] { new CaesarCipher(1), new RsaCipher("key.xml", true) } : Array.Empty<ICipher>();
            var result = new Client(serverAddress, (ushort)port.Value, ciphers: ciphers)
            {
                ReceivedFilesDirectory = Path.Combine(ReceivedFilesRoot, name)
            };
            result.FileReceived += (s, e) => AppendFileReceived(output, e);
            result.ErrorOccurred += (s, e) => AppendLine(output, $"[Error] {e.Exception.Message}");
            return result;
        }

        private async void BtnSendFilesToClients_Click(object sender, EventArgs e)
        {
            try
            {
                var runningServer = server;
                if (runningServer == null)
                {
                    ErrorBox.Show("Server is not running", "Start the server first.");
                    return;
                }

                var files = SelectFilesToSend();
                if (files != null)
                {
                    await SendFilesAsync(btnSendFilesToClients, () => runningServer.SendFilesToAllClients(files));
                }
            }
            catch (Exception ex)
            {
                ErrorBox.Show(ex);
            }
        }

        private async void BtnSendFilesToServer_Click(object sender, EventArgs e)
        {
            try
            {
                var files = SelectFilesToSend();
                if (files != null)
                {
                    var connectedClient = GetConnectedClient();
                    connectedClient.FileSigningKey = GetFileSigningKey(chkClientSignFiles);
                    await SendFilesAsync(btnSendFilesToServer, () => connectedClient.SendFiles(files));
                }
            }
            catch (Exception ex)
            {
                ErrorBox.Show(ex);
            }
        }

        private async void BtnSendFilesToServer2_Click(object sender, EventArgs e)
        {
            try
            {
                var files = SelectFilesToSend();
                if (files != null)
                {
                    var connectedClient = GetConnectedClient2();
                    connectedClient.FileSigningKey = GetFileSigningKey(chkClientSignFiles2);
                    await SendFilesAsync(btnSendFilesToServer2, () => connectedClient.SendFiles(files));
                }
            }
            catch (Exception ex)
            {
                ErrorBox.Show(ex);
            }
        }

        private void ChkRequireSignedFiles_CheckedChanged(object sender, EventArgs e)
        {
            try
            {
                if (server != null)
                {
                    server.TrustedFileSigners = GetTrustedFileSigners();
                }
            }
            catch (Exception ex)
            {
                ErrorBox.Show(ex);
            }
        }

        /// <summary>
        /// The server trusts the public part of the signing key the clients sign with when "Sign files" is checked.
        /// </summary>
        private RSAParameters[] GetTrustedFileSigners()
        {
            if (!chkRequireSignedFiles.Checked)
            {
                return null;
            }

            EnsureFileSigningKey();
            return new[] { RsaKeyLoader.LoadRsaParametersFromXml(FileSigningPublicKeyPath, false) };
        }

        private static RSAParameters? GetFileSigningKey(CheckBox signFiles)
        {
            if (!signFiles.Checked)
            {
                return null;
            }

            EnsureFileSigningKey();
            return RsaKeyLoader.LoadRsaParametersFromXml(FileSigningKeyPath, true);
        }

        private static void EnsureFileSigningKey()
        {
            if (!File.Exists(FileSigningKeyPath) || !File.Exists(FileSigningPublicKeyPath))
            {
                GenerateKeyFiles(FileSigningKeyPath, FileSigningPublicKeyPath);
            }
        }

        /// <summary>
        /// Writes a new key pair: the private key file and a public key file without private parameters.
        /// A leftover file of an earlier pair is deleted first, because the generator never overwrites files.
        /// </summary>
        private static void GenerateKeyFiles(string privateKeyPath, string publicKeyPath)
        {
            File.Delete(privateKeyPath);
            File.Delete(publicKeyPath);
            RsaKeyGenerator.GenerateKeyFiles(privateKeyPath, publicKeyPath, 2048);
        }

        /// <summary>
        /// The test server and the test clients share one self-signed certificate: the clients pin its hash.
        /// </summary>
        private void ApplyTls(Client target, CheckBox useTls)
        {
            if (!target.Socket.Connected)
            {
                target.UseTls = useTls.Checked;
                target.TlsServerCertificateHash = useTls.Checked ? TlsSupport.GetCertificateHash(GetTlsCertificate()) : null;
            }
        }

        private X509Certificate2 GetTlsCertificate()
        {
            if (tlsCertificate == null)
            {
                if (!File.Exists(TlsCertificatePath))
                {
                    CreateTlsCertificate();
                }
#if NETFRAMEWORK
                tlsCertificate = new X509Certificate2(TlsCertificatePath, TlsCertificatePassword);
#else
                tlsCertificate = X509CertificateLoader.LoadPkcs12FromFile(TlsCertificatePath, TlsCertificatePassword);
#endif
            }
            return tlsCertificate;
        }

        private static void CreateTlsCertificate()
        {
#if NETFRAMEWORK
            throw new InvalidOperationException($"Start the .NET 10 build once with TLS to create {TlsCertificatePath}, or put a certificate there (password: {TlsCertificatePassword}).");
#else
            using (var rsa = RSA.Create(2048))
            {
                var request = new CertificateRequest("CN=Mtf.Network test server", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                var names = new SubjectAlternativeNameBuilder();
                names.AddDnsName("localhost");
                names.AddIpAddress(System.Net.IPAddress.Loopback);
                request.CertificateExtensions.Add(names.Build());
                using (var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10)))
                {
                    File.WriteAllBytes(TlsCertificatePath, certificate.Export(X509ContentType.Pfx, TlsCertificatePassword));
                }
            }
#endif
        }

        private static string[] SelectFilesToSend()
        {
            using (var dialog = new OpenFileDialog { Multiselect = true, Title = "Select the files to send" })
            {
                return dialog.ShowDialog() == DialogResult.OK ? dialog.FileNames : null;
            }
        }

        /// <summary>
        /// Sends on a worker thread, so the window keeps responding while large files are being sent.
        /// </summary>
        private static async Task SendFilesAsync(Button button, Func<bool> send)
        {
            button.Enabled = false;
            try
            {
                if (!await Task.Run(send))
                {
                    ErrorBox.Show("Sending files failed", "The connection is not open.");
                }
            }
            finally
            {
                button.Enabled = true;
            }
        }

        private void AppendFileReceived(RichTextBox output, FileReceivedEventArgs e)
        {
            AppendLine(output, $"[File {e.FileIndex + 1}/{e.FileCount}] {e.FileName} ({e.Length} bytes) saved to {e.FilePath}");
        }

        private void AppendLine(RichTextBox output, string text)
        {
            BeginInvoke((Action)(() => output.AppendText($"{Environment.NewLine}{text}{Environment.NewLine}")));
        }

        private void ClientDataArrivedEventHandler(object sender, DataArrivedEventArgs e)
        {
            Invoke((Action)(() =>
            {
                rtbClientReceived.AppendText($"{client?.Encoding.GetString(e.Data)}");
            }));
        }

        private void ClientDataArrivedEventHandler2(object sender, DataArrivedEventArgs e)
        {
            Invoke((Action)(() =>
            {
                rtbClientReceived2.AppendText($"{client2?.Encoding.GetString(e.Data)}");
            }));
        }

        private void BtnFtpAuthenticate_Click(object sender, EventArgs e)
        {
            try
            {
                ftpClient = new FtpClient(tbFtpHost.Text.Replace("ftp://", String.Empty), (ushort)nudFtpPort.Value);
                ftpClient.DataArrived += FtpClient_DataArrived;
                ftpClient.ErrorOccurred += FtpClient_ErrorOccurred;
                ftpClient.MessageSent += FtpClient_MessageSent;
                ftpClient.MessageReceived += FtpClient_MessageReceived;
                ftpClient.Connect();
                ftpClient.User(tbFtpUser.Text);
                ftpClient.Password(pbFtpPassword.Password);
            }
            catch (Exception ex)
            {
                ErrorBox.Show(ex);
            }
        }

        private void FtpClient_DataArrived(object sender, DataArrivedEventArgs e)
        {
            Invoke((Action)(() => { rtbFtpCommunication.AppendText(String.Concat("Data received: ", ftpClient.Encoding.GetString(e.Data), Environment.NewLine)); }));
        }

        private void FtpClient_ErrorOccurred(object sender, ExceptionEventArgs e)
        {
            ErrorBox.Show(e.Exception);
        }

        private void FtpClient_MessageSent(object sender, MessageEventArgs e)
        {
            Invoke((Action)(() => { rtbFtpCommunication.AppendText(String.Concat("Message sent: ", e.Message, Environment.NewLine)); }));
        }

        private void FtpClient_MessageReceived(object sender, MessageEventArgs e)
        {
            Invoke((Action)(() => { rtbFtpCommunication.AppendText(String.Concat("Message received: ", e.Message, Environment.NewLine)); }));
        }

        private async void BtnSendFtpCommand_Click(object sender, EventArgs e)
        {
            try
            {
                var commandParameter = tbFtpCommandParameter.Text;
                switch (cbFtpCommands.Text)
                {
                    case "ChangePath":
                        await ftpClient.ChangeWorkingDirectory(commandParameter);
                        break;
                    case "DeleteFile":
                        await ftpClient.DeleteFile(commandParameter);
                        break;
                    case "Help":
                        await ftpClient.Help(commandParameter);
                        break;
                    case "List":
                        await ftpClient.List(commandParameter);
                        break;
                    case "GetModificationDate":
                        await ftpClient.GetModificationDate(commandParameter);
                        break;
                    case "MakeDirectory":
                        await ftpClient.MakeDirectory(commandParameter);
                        break;
                    case "SetTransferMode":
                        if (Enum.TryParse(commandParameter, out FtpTransferMode transferMode))
                            await ftpClient.SetTransferMode(transferMode);
                        break;
                    case "Port":
                        await ftpClient.Port(commandParameter);
                        break;
                    case "ContinueDownload":
                        if (ulong.TryParse(commandParameter, out ulong byteOffset))
                            await ftpClient.ContinueDownload(byteOffset);
                        break;
                    case "Download":
                        await ftpClient.Download(commandParameter);
                        break;
                    case "RemoveDirectory":
                        await ftpClient.RemoveDirectory(commandParameter);
                        break;
                    case "RenameFile":
                        await ftpClient.RenameFile(commandParameter);
                        break;
                    case "RenameTo":
                        await ftpClient.RenameTo(commandParameter);
                        break;
                    case "ShellExecute":
                        await ftpClient.ShellExecute(commandParameter);
                        break;
                    case "GetSize":
                        await ftpClient.GetSize(commandParameter);
                        break;
                    case "Status":
                        await ftpClient.Status();
                        break;
                    case "Store":
                        await ftpClient.Store(commandParameter);
                        break;
                    case "CreateNewFile":
                        await ftpClient.CreateNewFile(commandParameter);
                        break;
                    case "SetFileStructure":
                        if (Enum.TryParse(commandParameter, out FtpFileStructure fileStructure))
                            await ftpClient.SetFileStructure(fileStructure);
                        break;
                    case "SetTransferType":
                        if (Enum.TryParse(commandParameter, out FtpTransferType transferType))
                            await ftpClient.SetTransferType(transferType);
                        break;
                    case "Abort":
                        await ftpClient.Abort();
                        break;
                    case "ChangeToParentDirectory":
                        await ftpClient.ChangeToParentDirectory();
                        break;
                    case "PassiveMode":
                        await ftpClient.PassiveMode();
                        break;
                    case "Reinitialize":
                        await ftpClient.Reinitialize();
                        break;
                    case "Quit":
                        await ftpClient.Quit();
                        break;
                    case "PrintWorkingDirectory":
                        await ftpClient.PrintWorkingDirectory();
                        break;
                    case "SystemInfo":
                        await ftpClient.SystemInfo();
                        break;
                    case "NoOperation":
                        await ftpClient.NoOperation();
                        break;
                    case "ExtendedPrintWorkingDirectory":
                        await ftpClient.ExtendedPrintWorkingDirectory();
                        break;
                    case "ExtendedChangeWorkingDirectory":
                        await ftpClient.ExtendedChangeWorkingDirectory(commandParameter);
                        break;
                    case "GetFolderInfo":
                        await ftpClient.GetFolderInfo();
                        break;
                    case "GetFileInfo":
                        await ftpClient.GetFileInfo(commandParameter);
                        break;
                    case "User":
                        await ftpClient.User(commandParameter);
                        break;
                    case "Password":
                        await ftpClient.Password(commandParameter);
                        break;
                    default:
                        ErrorBox.Show("Unknown FTP command", $"Cannot recognize command: {cbFtpCommands.Text}");
                        break;
                }
            }
            catch (Exception ex)
            {
                ErrorBox.Show(ex);
            }
        }

        private void BtnTelnetConnect_Click(object sender, EventArgs e)
        {
            telnetClient = new TelnetClient(tbTelnetHost.Text, (ushort)nudTelnetPort.Value);
            Connect(telnetClient, rtbTelnetCommunication);
        }

        private void BtnSendToTelnetServer_Click(object sender, EventArgs e)
        {
            try
            {
                telnetClient?.Send(tbTelnetCommand.Text, true);
                tbTelnetCommand.Text = String.Empty;
            }
            catch (Exception ex)
            {
                ErrorBox.Show(ex);
            }
        }

        private void BtnSmtpConnect_Click(object sender, EventArgs e)
        {
            smtpClient = new SmtpClient(tbSmtpHost.Text, (ushort)nudSmtpPort.Value);
            Connect(smtpClient, rtbSmtpCommunication);
        }

        private void TbSendToSmtpServer_Click(object sender, EventArgs e)
        {
            try
            {
                string[] credentials;
                var commandParameter = rtbSmtpParams.Text;
                switch (cbSmtpCommands.Text)
                {
                    case "HELO":
                        smtpClient.Helo(tbSmtpHost.Text);
                        break;
                    case "EHLO":
                        smtpClient.Ehlo(tbSmtpHost.Text);
                        break;
                    case "STARTTLS":
                        smtpClient.StartTls();
                        break;
                    case "DATA":
                        smtpClient.Data();
                        break;
                    case "RSET":
                        smtpClient.Reset();
                        break;
                    case "TURN":
                        smtpClient.Turn();
                        break;
                    case "EXPN":
                        smtpClient.Expanse(rtbSmtpParams.Text);
                        break;
                    case "NOOP":
                        smtpClient.NoOperation();
                        break;
                    case "AUTH PLAIN":
                        credentials = rtbSmtpParams.Text.Split(';');
                        smtpClient.Authenticate(SmtpAuthenticationMechanism.Plain, credentials[0], credentials[1]);
                        break;
                    case "AUTH LOGIN":
                        credentials = rtbSmtpParams.Text.Split(';');
                        smtpClient.Authenticate(SmtpAuthenticationMechanism.Login, credentials[0], credentials[1]);
                        break;
                    case "AUTH CRAM-MD5":
                        credentials = rtbSmtpParams.Text.Split(';');
                        smtpClient.Authenticate(SmtpAuthenticationMechanism.CramMd5, credentials[0], credentials[1]);
                        break;
                    case "AUTH DIGEST-MD5":
                        credentials = rtbSmtpParams.Text.Split(';');
                        smtpClient.Authenticate(SmtpAuthenticationMechanism.DigestMd5, credentials[0], credentials[1]);
                        break;
                    case "AUTH XOAUTH2":
                        credentials = rtbSmtpParams.Text.Split(';');
                        smtpClient.Authenticate(SmtpAuthenticationMechanism.XoAuth2, credentials[0], credentials[1]);
                        break;
                    case "MAIL FROM":
                        smtpClient.MailFrom(rtbSmtpParams.Text);
                        break;
                    case "SEND FROM":
                        smtpClient.SendFrom(rtbSmtpParams.Text);
                        break;
                    case "SOML FROM":
                        smtpClient.SendOrMailFrom(rtbSmtpParams.Text);
                        break;
                    case "SAML FROM":
                        smtpClient.SamlFrom(rtbSmtpParams.Text);
                        break;
                    case "SIZE":
                        var mailFromAndSize = rtbSmtpParams.Text.Split(';');
                        smtpClient.MailFrom(mailFromAndSize[0], Convert.ToUInt64(mailFromAndSize[1]));
                        break;
                    case "VRFY":
                        smtpClient.Verify(rtbSmtpParams.Text);
                        break;
                    case "QUIT":
                        smtpClient.Quit();
                        break;
                    default:
                        ErrorBox.Show("Unknown SMTP command", $"Cannot recognize command: {cbSmtpCommands.Text}");
                        break;
                }
                rtbSmtpParams.Text = String.Empty;
            }
            catch (Exception ex)
            {
                ErrorBox.Show(ex);
            }
        }

        private void BtnPop3Connect_Click(object sender, EventArgs e)
        {
            pop3Client = new Pop3Client(tbPop3Host.Text, (ushort)nudPop3Port.Value);
            Connect(pop3Client, rtbPop3Communication);
        }

        private void BtnSendToPop3Server_Click(object sender, EventArgs e)
        {
            try
            {
                string[] credentials;
                var commandParameter = rtbPop3Param.Text;
                switch (cbPop3Commands.Text)
                {
                    case "USER":
                        pop3Client.User(rtbPop3Param.Text);
                        break;
                    case "PASS":
                        pop3Client.Pass(rtbPop3Param.Text);
                        break;
                    case "LIST":
                        pop3Client.List(rtbPop3Param.Text);
                        break;
                    case "RETR":
                        pop3Client.Retrieve(rtbPop3Param.Text);
                        break;
                    case "RSET":
                        pop3Client.Reset();
                        break;
                    case "DELE":
                        pop3Client.Delete(rtbPop3Param.Text);
                        break;
                    case "NOOP":
                        pop3Client.NoOperation();
                        break;
                    case "TOP":
                        var parameters = rtbPop3Param.Text.Split(';');
                        pop3Client.Top(parameters[0], Convert.ToUInt16(parameters[1]));
                        break;
                    case "APOP":
                        credentials = rtbPop3Param.Text.Split(';');
                        pop3Client.Apop(credentials[0], credentials[1]);
                        break;
                    case "STAT":
                        pop3Client.GetStatus();
                        break;
                    case "UIDL":
                        pop3Client.Uidl(rtbPop3Param.Text);
                        break;
                    case "QUIT":
                        pop3Client.Quit();
                        break;
                    default:
                        ErrorBox.Show("Unknown POP3 command", $"Cannot recognize command: {cbPop3Commands.Text}");
                        break;
                }
                rtbPop3Param.Text = String.Empty;
            }
            catch (Exception ex)
            {
                ErrorBox.Show(ex);
            }
        }

        private void BtnHttpSend_Click(object sender, EventArgs e)
        {
            try
            {
                var httpClient = new HttpClient(new Uri(tbHttpHost.Text));
                Connect(httpClient, rtbHttpCommunication);
                httpClient.Send(new HttpPacket(new Uri(tbHttpHost.Text)));
            }
            catch (Exception ex)
            {
                ErrorBox.Show(ex);
            }
        }

        private void Connect(Client client, RichTextBox communication)
        {
            try
            {
                client.DataArrived += (object sender, DataArrivedEventArgs e) =>
                {
                    Invoke((Action)(() =>
                    {
                        communication.AppendText(String.Concat("Data received: ", client.Encoding.GetString(e.Data), Environment.NewLine));
                    }));
                };
                client.MessageSent += (object sender, MessageEventArgs e) =>
                {
                    Invoke((Action)(() =>
                    {
                        communication.AppendText(String.Concat("Message sent: ", e.Message, Environment.NewLine));
                    }));
                };
                client.ErrorOccurred += (object sender, ExceptionEventArgs e) => { ErrorBox.Show(e.Exception); };
                client.Connect();
            }
            catch (Exception ex)
            {
                ErrorBox.Show(ex);
            }
        }

        private async void BtnDiscover_Click(object sender, EventArgs e)
        {
            lvUPnPDevices.Items.Clear();
            var upnpClient = new UpnpClient();
            upnpClient.DeviceDiscovered += DeviceDiscoveredHandler;
            upnpClient.Connect();
            await upnpClient.SendDiscoveryMessage();
        }

        private void DeviceDiscoveredHandler(object sender, DeviceDiscoveredEventArgs args)
        {
            if (args.Device.Manufacturer?.Equals("Pelco", StringComparison.OrdinalIgnoreCase) == true)
            {
                BeginInvoke((Action)(() => { lvUPnPDevices.Items.Add(new ListViewItem(args.Device.IPAddress)); }));
            }
        }

        private void BtnSendRequest_Click(object sender, EventArgs e)
        {
            try
            {
                rtbResult.Text = SoapClient.SendRequest(new Uri(tbSoapUri.Text), tbFunctionUrn.Text, tbServiceId.Text, tbResultTagName.Text);
            }
            catch (Exception ex)
            {
                rtbResult.Text = ex.ToString();
            }
        }

        const string sunellCameraIp = "192.168.0.201";
        const string sunellCameraUsername = "admin";
        const string sunellCameraPassword = "Tibi2025";
        const int cameraId = 1;
        const int streamId = 1;
        private Client pageClient;

        private void BtnSunellCameraTest_Click(object sender, EventArgs e)
        {
            try
            {
                pageClient = new Client(sunellCameraIp, 30001);
                pageClient.DataArrived += DataArrived;
                pageClient.Connect();

                //pageClient.Send(new byte[] { 0x00, 0x00, 0x00, 0x00, 0x80, 0x02, 0x20, 0x00, 0x82, 0x22, 0x00, 0x00, 0x02, 0x04, 0x05, 0xb4, 0x01, 0x03, 0x03, 0x02, 0x01, 0x01, 0x04, 0x02 });

                var auth_1 = new byte[] { 0xff, 0x01, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x12, 0x5c, 0x5c, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0xde, 0x00, 0x00, 0x00, 0x02, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x92, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 };
                var auth_2 = new byte[48 - sunellCameraIp.Length];
                var auth_3 = new byte[] { 0x75, 0x31 };
                var auth_4 = new byte[32 - sunellCameraUsername.Length];
                var auth_5 = new byte[32 - sunellCameraPassword.Length];

                var msg = AppendByteArrays(auth_1, Encoding.ASCII.GetBytes(sunellCameraIp), auth_2, auth_3, Encoding.ASCII.GetBytes(sunellCameraUsername), auth_4, Encoding.ASCII.GetBytes(sunellCameraPassword), auth_5);
                pageClient.Send(msg);

                auth_1 = new byte[] { 0xff, 0x01, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x02, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x08, 0x00, 0x00, 0x01, 0x99, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0xbc };
                auth_2 = Encoding.ASCII.GetBytes(String.Format("<StreamURIRequestInfo UserName=\"{0}\" Password=\"{1}\" CameraID=\"{2}\" StreamID=\"{3}\" RtspTransferProtocol=\"2\">", sunellCameraUsername, sunellCameraPassword, cameraId, streamId));
                auth_3 = new byte[] { 0x0a, 0x09 };
                auth_4 = Encoding.ASCII.GetBytes(String.Format("<Addr IP=\"{0}\" Port=\"554\" IPProtoVar=\"1\" />", sunellCameraIp));
                auth_5 = new byte[] { 0x0a };
                var auth_6 = Encoding.ASCII.GetBytes("</StreamURIRequestInfo>");
                var auth_7 = new byte[] { 0x0a, 0x00 };

                msg = AppendByteArrays(auth_1, auth_2, auth_3, auth_4, auth_5, auth_6, auth_7);
                pageClient.Send(msg);
            }
            catch (Exception ex)
            {
                ErrorBox.Show(ex);
            }
        }

        public static byte[] AppendByteArrays(params byte[][] arrays)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                foreach (byte[] array in arrays)
                {
                    ms.Write(array, 0, array.Length);
                }
                return ms.ToArray();
            }
        }

        private void DataArrived(object sender, DataArrivedEventArgs e)
        {
            var message = Encoding.ASCII.GetString(e.Data);
            InfoBox.Show("Data arrived to client", message);
        }

        private void BtnStartCaptureImage_Click(object sender, EventArgs e)
        {
            try
            {
                var vcc = new VideoCaptureClient(tbImageProviderIpAddress.Text, (ushort)nudImageProviderPort.Value);
                vcc.BufferSize = 409600;
                vcc.FrameArrived += Vcc_FrameArrived;
                vcc.Start(20000);
            }
            catch (Exception ex)
            {
                ErrorBox.Show(ex);
            }
        }

        Image lastImage;

        private void Vcc_FrameArrived(object sender, FrameArrivedEventArgs e)
        {
            Invoke((Action)(() =>
            {
                lastImage?.Dispose();
                pbVideoCaptureImage.Image = e.Frame;
                lastImage = e.Frame;
            }));
        }

        private void BtnStartVncServer_Click(object sender, EventArgs e)
        {
            // The clients need this password; without one typed in, a random one is made and shown.
            if (String.IsNullOrEmpty(tbVncPassword.Text))
            {
                tbVncPassword.Text = Convert.ToBase64String(Guid.NewGuid().ToByteArray()).TrimEnd('=');
            }

            vncServer = new VncServer(new ScreenInfoProvider(), tbVncPassword.Text);
            vncServer.Start();

            lblVncServerStatus.Text = vncServer.ToString();
            tbVncClientIpAddress.Text = vncServer.CommandServerIpAddress;
            nudVncClientIpAddress.Value = vncServer.CommandServer.ListenerPortOfServer;
        }

        private void BtnStartVncClient_Click(object sender, EventArgs e)
        {
            if (!String.IsNullOrEmpty(tbVncClientIpAddress.Text))
            {
                vncClient = new VncClient(tbVncClientIpAddress.Text, (ushort)nudVncClientIpAddress.Value, tbVncPassword.Text);
                vncClient.FrameArrived += VncClient_FrameArrived;
                vncClient.Start();
            }
        }

        private void VncClient_FrameArrived(object sender, FrameArrivedEventArgs e)
        {
            Invoke((Action)(() =>
            {
                pbVncImages.Image = (Image)e.Frame.Clone();
                e.Frame.Dispose();
            }));
        }

        private void BtnStartAppWithPsExec_Click(object sender, EventArgs e)
        {
            try
            {
                var output = new StringBuilder();

                //var process = ProcessUtils.StartApplicationWithPsExec("calc");
                var process = ProcessUtils.StartApplicationWithPsExec("systeminfo", "192.168.0.246", "Sup_dev_env", "pass", encoding: Encoding.GetEncoding(852),
                    outputDataReceived: (_, d) => { output.AppendLine(d.Data); }, errorDataReceived: (_, d) => { output.AppendLine(d.Data); });

                process.WaitForExit();
                rtbOutput.Text = output.ToString();
            }
            catch (Exception ex)
            {
                ErrorBox.Show(ex);
            }
        }
    }
}
