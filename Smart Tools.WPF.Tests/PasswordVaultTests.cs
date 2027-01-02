using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.Diagnostics;
using System.IO;
using Xunit;

namespace Smart_Tools.WPF.Tests
{
    /// <summary>The vault can lock itself while a slow password step is running. Nothing may be lost then.</summary>
    public sealed class PasswordVaultTests : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("vault-test").FullName;
        private string VaultFile => Path.Combine(_folder, "vault.svlt");

        public void Dispose() => Directory.Delete(_folder, true);

        private async Task<(PasswordVaultManager Vault, TimeSpan OneKey)> NewVaultAsync()
        {
            var vault = new PasswordVaultManager(VaultFile);
            var watch = Stopwatch.StartNew();
            await vault.CreateAsync("old".ToCharArray());
            var oneKey = watch.Elapsed;
            for (int i = 0; i < 3; i++) vault.Upsert(new VaultEntry { Title = "site " + i, Password = "p" + i });
            return (vault, oneKey);
        }

        private static async Task<int> CountAsync(string file, string password)
        {
            using var vault = new PasswordVaultManager(file);
            return await vault.UnlockAsync(password.ToCharArray()) == VaultOpenResult.Ok ? vault.Entries.Count : -1;
        }

        // Changing the password makes two keys: 0 locks during the first, 1.5 during the second.
        [Theory]
        [InlineData(0)]
        [InlineData(1.5)]
        public async Task Locking_while_the_password_changes_keeps_every_entry(double keysDone)
        {
            var (vault, oneKey) = await NewVaultAsync();
            var change = vault.ChangeMasterPasswordAsync("old".ToCharArray(), "new".ToCharArray());
            if (keysDone > 0) await Task.Delay(oneKey * keysDone, TestContext.Current.CancellationToken);
            vault.Lock();
            try { await change; }
            catch (InvalidOperationException) { }

            Assert.Equal(3, Math.Max(await CountAsync(VaultFile, "old"), await CountAsync(VaultFile, "new")));
        }

        [Fact]
        public async Task Changing_the_password_normally_keeps_every_entry_and_retires_the_old_one()
        {
            var (vault, _) = await NewVaultAsync();
            Assert.True(await vault.ChangeMasterPasswordAsync("old".ToCharArray(), "new".ToCharArray()));
            Assert.Equal(3, await CountAsync(VaultFile, "new"));
            Assert.Equal(-1, await CountAsync(VaultFile, "old"));
            Assert.False(vault.HasBackupFile);
        }

        [Fact]
        public async Task Locking_during_a_backup_writes_no_empty_backup()
        {
            var (vault, _) = await NewVaultAsync();
            string backup = Path.Combine(_folder, "backup.svlt");
            var export = vault.ExportBackupAsync(backup, "b".ToCharArray());
            vault.Lock();
            await Assert.ThrowsAsync<InvalidOperationException>(() => export);
            Assert.False(File.Exists(backup));
        }

        [Fact]
        public async Task Locking_during_a_restore_adds_nothing()
        {
            var (vault, _) = await NewVaultAsync();
            string backup = Path.Combine(_folder, "backup.svlt");
            await vault.ExportBackupAsync(backup, "b".ToCharArray());
            vault.Remove(vault.Entries[0].Id);
            var import = vault.ImportBackupAsync(backup, "b".ToCharArray());
            vault.Lock();
            await Assert.ThrowsAsync<InvalidOperationException>(() => import);
            Assert.Empty(vault.Entries);
            Assert.Equal(2, await CountAsync(VaultFile, "old"));
        }
    }
}
