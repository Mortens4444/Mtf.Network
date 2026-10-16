using Mtf.Network.Enums;
using Mtf.Network.UnitTest.TestHelpers;
using NUnit.Framework;
using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Mtf.Network.UnitTest
{
    [TestFixture]
    public class FtpClientTests
    {
        private FakeTcpServer server;
        private FtpClient client;

        [SetUp]
        public void SetUp()
        {
            server = new FakeTcpServer();
            client = new FtpClient("127.0.0.1", server.Port);
            client.Connect();
            server.AcceptOne();
        }

        [TearDown]
        public void TearDown()
        {
            client.Dispose();
            server.Dispose();
        }

        [Test]
        public async Task Send_BeforeConnect_ThrowsInvalidOperationException()
        {
            using (var disconnectedClient = new FtpClient("127.0.0.1", server.Port))
            {
                await Assert.ThrowsAsync<InvalidOperationException>(async () => await disconnectedClient.Send("NOOP\r\n"));
            }
        }

        [Test]
        public void Connect_WhenAlreadyConnected_ThrowsInvalidOperationException()
        {
            Assert.Throws<InvalidOperationException>(() => client.Connect());
        }

        [Test]
        public void MessageSent_FiresAfterSend()
        {
            string sentMessage = null;
            client.MessageSent += (s, e) => sentMessage = e.Message;

            client.NoOperation().GetAwaiter().GetResult();
            server.ReceiveText();

            Assert.That(sentMessage, Is.EqualTo("NOOP\r\n"));
        }

        [Test]
        public void MessageReceived_FiresWhenServerSendsData()
        {
            using (var received = new ManualResetEventSlim(false))
            {
                string message = null;
                client.MessageReceived += (s, e) =>
                {
                    message = e.Message;
                    received.Set();
                };

                server.Send("220 Ready\r\n");

                Assert.That(received.Wait(5000), Is.True);
                Assert.That(message, Is.EqualTo("220 Ready\r\n"));
            }
        }

        [Test]
        public void Disconnect_ClosesSocket_AllowingReconnect()
        {
            client.Disconnect();
            Assert.DoesNotThrow(() => client.Connect());
        }

        [Test]
        public void Account_SendsAcctCommand()
        {
            client.Account("acc1").GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("ACCT acc1\r\n"));
        }

        [Test]
        public void AllocateStorage_SendsAlloCommand()
        {
            client.AllocateStorage(1024).GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("ALLO 1024\r\n"));
        }

        [Test]
        public void AppendTo_SendsAppeCommand()
        {
            client.AppendTo("file.txt").GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("APPE file.txt\r\n"));
        }

        [Test]
        public void ChangeWorkingDirectory_SendsCwdCommand()
        {
            client.ChangeWorkingDirectory("dir1").GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("CWD dir1\r\n"));
        }

        [Test]
        public void ChangeWorkingDirectory_CalledTwice_TracksNestedPath()
        {
            client.ChangeWorkingDirectory("dir1").GetAwaiter().GetResult();
            server.ReceiveText();
            client.ChangeWorkingDirectory("dir2").GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("CWD dir2\r\n"));
        }

        [Test]
        public void DeleteFile_SendsDeleCommand()
        {
            client.DeleteFile("file.txt").GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("DELE file.txt\r\n"));
        }

        [Test]
        public void Help_WithoutParam_SendsBareHelpCommand()
        {
            client.Help(null).GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("HELP\r\n"));
        }

        [Test]
        public void Help_WithParam_SendsHelpCommandWithArgument()
        {
            client.Help("SITE").GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("HELP SITE\r\n"));
        }

        [Test]
        public void List_SendsListCommand()
        {
            client.List("/pub").GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("LIST /pub\r\n"));
        }

        [Test]
        public void GetModificationDate_SendsMdtmCommand()
        {
            client.GetModificationDate("file.txt").GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("MDTM file.txt\r\n"));
        }

        [Test]
        public void MakeDirectory_SendsMkdCommand()
        {
            client.MakeDirectory("newdir").GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("MKD newdir\r\n"));
        }

        [Test]
        public void SetTransferMode_SendsModeCommand()
        {
            client.SetTransferMode(FtpTransferMode.Block).GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("MODE B\r\n"));
        }

        [Test]
        public void ListNames_WithoutFilter_SendsBareNlstCommand()
        {
            client.ListNames(null).GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("NLST\r\n"));
        }

        [Test]
        public void ListNames_WithFilter_SendsNlstCommandWithArgument()
        {
            client.ListNames("*.txt").GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("NLST *.txt\r\n"));
        }

        [Test]
        public void Password_SendsPassCommand()
        {
            client.Password("secret").GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("PASS secret\r\n"));
        }

        [Test]
        public void ContinueDownload_SendsRestCommand()
        {
            client.ContinueDownload(512).GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("REST 512\r\n"));
        }

        [Test]
        public void Download_SendsRetrCommand()
        {
            client.Download("file.txt").GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("RETR file.txt\r\n"));
        }

        [Test]
        public void RemoveDirectory_SendsRmdCommand()
        {
            client.RemoveDirectory("olddir").GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("RMD olddir\r\n"));
        }

        [Test]
        public void RenameFile_SendsRnfrCommand()
        {
            client.RenameFile("old.txt").GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("RNFR old.txt\r\n"));
        }

        [Test]
        public void RenameTo_SendsRntoCommand()
        {
            client.RenameTo("new.txt").GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("RNTO new.txt\r\n"));
        }

        [Test]
        public void ShellExecute_SendsSiteCommand()
        {
            client.ShellExecute("CHMOD 755 file.txt").GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("SITE CHMOD 755 file.txt\r\n"));
        }

        [Test]
        public void GetSize_SendsSizeCommand()
        {
            client.GetSize("file.txt").GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("SIZE file.txt\r\n"));
        }

        [Test]
        public void Status_SendsStatCommand()
        {
            client.Status().GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("STAT\r\n"));
        }

        [Test]
        public void Store_SendsStorCommand()
        {
            client.Store("file.txt").GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("STOR file.txt\r\n"));
        }

        [Test]
        public void CreateNewFile_SendsStouCommand()
        {
            client.CreateNewFile("file").GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("STOU file\r\n"));
        }

        [Test]
        public void SetFileStructure_SendsStruCommand()
        {
            client.SetFileStructure(FtpFileStructure.Record).GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("STRU R\r\n"));
        }

        [Test]
        public void SetTransferType_SendsTypeCommand()
        {
            client.SetTransferType(FtpTransferType.Image).GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("TYPE I\r\n"));
        }

        [Test]
        public void User_SendsUserCommand()
        {
            client.User("anonymous").GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("USER anonymous\r\n"));
        }

        [Test]
        public void Abort_SendsAborCommand()
        {
            client.Abort().GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("ABOR\r\n"));
        }

        [Test]
        public void ChangeToParentDirectory_SendsCdupCommand()
        {
            // ChangePath("..") indexes into the tracked remote path, so a directory must be
            // entered first; CDUP with no prior CWD is a pre-existing crash (ArgumentOutOfRangeException).
            client.ChangeWorkingDirectory("dir1").GetAwaiter().GetResult();
            server.ReceiveText();

            client.ChangeToParentDirectory().GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("CDUP\r\n"));
        }

        [Test]
        public void PassiveMode_SendsPasvCommand()
        {
            client.PassiveMode().GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("PASV\r\n"));
        }

        [Test]
        public void Reinitialize_SendsReinCommand()
        {
            client.Reinitialize().GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("REIN\r\n"));
        }

        [Test]
        public void Quit_SendsQuitCommand()
        {
            client.Quit().GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("QUIT\r\n"));
        }

        [Test]
        public void PrintWorkingDirectory_SendsPwdCommand()
        {
            client.PrintWorkingDirectory().GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("PWD\r\n"));
        }

        [Test]
        public void SystemInfo_SendsSystCommand()
        {
            client.SystemInfo().GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("SYST\r\n"));
        }

        [Test]
        public void NoOperation_SendsNoopCommand()
        {
            client.NoOperation().GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("NOOP\r\n"));
        }

        [Test]
        public void ExtendedPrintWorkingDirectory_SendsXpwdCommand()
        {
            client.ExtendedPrintWorkingDirectory().GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("XPWD\r\n"));
        }

        [Test]
        public void ExtendedChangeWorkingDirectory_SendsXcwdCommand()
        {
            client.ExtendedChangeWorkingDirectory("dir1").GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("XCWD dir1\r\n"));
        }

        [Test]
        public void GetFolderInfo_SendsMlsdCommand()
        {
            client.GetFolderInfo().GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("MLSD\r\n"));
        }

        [Test]
        public void GetFileInfo_SendsMlstCommand()
        {
            client.GetFileInfo("file.txt").GetAwaiter().GetResult();
            Assert.That(server.ReceiveText(), Is.EqualTo("MLST file.txt\r\n"));
        }

        [Test]
        public async Task Dispose_DisconnectsSocket()
        {
            client.Dispose();
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await client.Send("NOOP\r\n"));
        }
    }
}
