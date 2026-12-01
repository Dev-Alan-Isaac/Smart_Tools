using Smart_Tools.WPF.Controllers;
using Xunit;

namespace Smart_Tools.WPF.Tests
{
    public class ServiceRemovalTests
    {
        private const string Windows = @"C:\WINDOWS";

        [Theory]
        [InlineData(@"C:\WINDOWS\system32\svchost.exe -k netsvcs -p")]
        [InlineData(@"""C:\Windows\System32\spoolsv.exe""")]
        [InlineData(@"%SystemRoot%\System32\svchost.exe -k LocalService")]
        [InlineData(@"%windir%\system32\lsass.exe")]
        [InlineData(@"\SystemRoot\System32\drivers\x.sys")]
        [InlineData(@"system32\DriverStore\FileRepository\x\y.exe")]
        [InlineData(@"\??\C:\Windows\system32\z.exe")]
        [InlineData(@"C:\ProgramData\Microsoft\Windows Defender\Platform\4.18.26100.4-0\NisSrv.exe")]
        [InlineData(@"""C:\Program Files\Windows Defender\MsMpEng.exe""")]
        [InlineData(@"""C:\Program Files\Windows Media Player\wmpnetwk.exe""")]
        [InlineData(@"C:\Program Files (x86)\Windows NT\Accessories\x.exe")]
        public void A_built_in_Windows_service_is_never_removed(string binaryPath) =>
            Assert.Equal(ServiceRemovalBlock.PartOfWindows, ServiceRemoval.Check("X", binaryPath, isCore: false, Windows));

        [Theory]
        [InlineData(@"""C:\Program Files\MyTest\MyService.exe"" --port 5000")]
        [InlineData(@"C:\Users\me\source\repos\Worker\bin\Debug\Worker.exe")]
        [InlineData(@"D:\Tools\agent.exe -service")]
        [InlineData(@"C:\Windows Tools\fake.exe")]   // a folder that only starts like "C:\Windows"
        [InlineData(@"""C:\Program Files\Contoso Windows Helper\svc.exe""")]   // "Windows" later in the name is fine
        public void A_service_a_program_or_project_installed_may_be_removed(string binaryPath) =>
            Assert.Equal(ServiceRemovalBlock.None, ServiceRemoval.Check("MyTest", binaryPath, isCore: false, Windows));

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void A_service_that_hides_its_program_is_not_removed(string binaryPath) =>
            Assert.Equal(ServiceRemovalBlock.UnknownProgram, ServiceRemoval.Check("LSM", binaryPath, isCore: false, Windows));

        [Fact]
        public void A_core_service_is_refused_wherever_its_program_is() =>
            Assert.Equal(ServiceRemovalBlock.Core, ServiceRemoval.Check("Winmgmt", @"D:\x.exe", isCore: true, Windows));

        [Fact]
        public void The_program_is_read_from_the_command_line()
        {
            Assert.Equal(@"C:\Program Files\A B\svc.exe", ServiceRemoval.ProgramPath(@"""C:\Program Files\A B\svc.exe"" -x", Windows));
            Assert.Equal(@"C:\WINDOWS\System32\svchost.exe", ServiceRemoval.ProgramPath(@"%SystemRoot%\System32\svchost.exe -k x", Windows));
            Assert.Equal(@"C:\WINDOWS\System32\drivers\a.sys", ServiceRemoval.ProgramPath(@"\SystemRoot\System32\drivers\a.sys", Windows));
        }

        [Fact]
        public void The_backup_file_name_is_safe()
        {
            Assert.Equal("MyService.reg", ServiceRemoval.BackupFileName("MyService"));
            Assert.Equal("a_b_c.reg", ServiceRemoval.BackupFileName("a/b:c"));
            Assert.Equal("service.reg", ServiceRemoval.BackupFileName(""));
        }
    }
}
