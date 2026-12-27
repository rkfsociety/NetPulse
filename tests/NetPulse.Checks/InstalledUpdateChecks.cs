using System.Security.Cryptography;
using System.Text.Json;
using PulseInstallation;

internal static class InstalledUpdateChecks
{
    private const string Product = "NetPulse";
    private const string AppId = "038D459A-5E74-4935-938F-7C0651C78D45";
    private const string Setup = "NetPulse-Setup-x64.exe";
    private const string Previous = "0.1.16";
    private const string Version = "0.1.17";
    private const int Pid = 12345;

    internal static async Task RunAsync(Action<bool, string> check)
    {
        if (!OperatingSystem.IsWindows()) return;
        string root = Directory.CreateTempSubdirectory("netpulse-installed-check-").FullName;
        try
        {
            string admissionRoot = Path.Combine(root, "Updates");
            check(!InstalledUpdate.HasAdmissionEvidence(admissionRoot), "Обычный запуск не требует существующего кэша");
            string admissionNonce = Guid.NewGuid().ToString("N");
            long started = DateTime.UtcNow.Ticks;
            InstalledUpdate.WriteAdmissionMarker(admissionRoot, root, Previous, Version, admissionNonce, Pid, started);
            string marker = Path.Combine(admissionRoot, "installed-admission-v1.json");
            byte[] originalMarker = File.ReadAllBytes(marker);
            check(InstalledUpdate.HasAdmissionEvidence(admissionRoot), "Передача блокирует обычный перезапуск ещё до stage");
            string portable = Path.Combine(root, "portable");
            string otherDirectory = Path.Combine(root, "other-registered");
            check(!InstalledUpdate.OrdinaryAdmissionAvailable(admissionRoot, root, null, false, false) &&
                  !InstalledUpdate.OrdinaryAdmissionAvailable(admissionRoot, root, otherDirectory, false, false),
                "Точный target блокируется при временно отсутствующей или несовпадающей регистрации");
            check(InstalledUpdate.OrdinaryAdmissionAvailable(admissionRoot, portable, root, false, true),
                "Независимая переносимая копия не блокируется чужим target и mutex");
            using (var admission = JsonDocument.Parse(originalMarker))
                check(admission.RootElement.GetProperty("nonce").GetString() == admissionNonce &&
                      admission.RootElement.GetProperty("parentStartTicks").GetInt64() == started &&
                      admission.RootElement.GetProperty("parentPid").GetInt32() == Pid &&
                      admission.RootElement.GetProperty("previousVersion").GetString() == Previous,
                    "Передача связана с версией и точным родительским процессом");
            bool duplicate = false;
            try { InstalledUpdate.WriteAdmissionMarker(admissionRoot, root, Previous, Version, Guid.NewGuid().ToString("N"), Pid, started); }
            catch (IOException) { duplicate = true; }
            check(duplicate && File.ReadAllBytes(marker).SequenceEqual(originalMarker),
                "Повторная передача не перезаписывает существующую");
            File.WriteAllText(marker, "неизвестное состояние");
            check(InstalledUpdate.HasAdmissionEvidence(admissionRoot), "Неизвестный marker не разблокирует обычный запуск");
            check(!InstalledUpdate.OrdinaryAdmissionAvailable(admissionRoot, root, null, true, false) &&
                  !InstalledUpdate.OrdinaryAdmissionAvailable(admissionRoot, root, root, false, false) &&
                  InstalledUpdate.OrdinaryAdmissionAvailable(admissionRoot, portable, null, false, false),
                "Повреждённая передача блокирует установленную, но не независимую переносимую копию");
            File.Delete(marker); // synthetic fixture only; production removal belongs to updater
            string incomplete = Path.Combine(admissionRoot, ".admission-" + admissionNonce + ".tmp");
            File.WriteAllText(incomplete, "incomplete");
            check(InstalledUpdate.HasAdmissionEvidence(admissionRoot), "Неполная атомарная передача остаётся блокировкой");
            File.Delete(incomplete);
            string cache = Path.Combine(admissionRoot, "rollback-v1");
            string unresolved = Path.Combine(cache, ".stage-" + admissionNonce);
            Directory.CreateDirectory(unresolved);
            check(InstalledUpdate.HasAdmissionEvidence(admissionRoot), "Незавершённый stage без marker обнаруживается");
            Directory.Delete(unresolved);
            Directory.CreateDirectory(Path.Combine(cache, Previous));
            check(!InstalledUpdate.HasAdmissionEvidence(admissionRoot), "Стабильный обычный запуск не зависит от содержимого старой пары");
            check(InstalledUpdate.OrdinaryAdmissionAvailable(admissionRoot, root, root, true, false) &&
                  !InstalledUpdate.OrdinaryAdmissionAvailable(admissionRoot, root, root, true, true),
                "Стабильная установка не требует пары; незавершённый legacy mutex блокирует");

            string nonce = Guid.NewGuid().ToString("N");
            string stage = Path.Combine(root, ".stage-" + nonce);
            Directory.CreateDirectory(stage);
            string transaction = Path.Combine(stage, "transaction.json");
            string healthy = Path.Combine(stage, "healthy.json");
            void Phase(string phase, string product = Product, string prior = Previous) =>
                File.WriteAllBytes(transaction, JsonSerializer.SerializeToUtf8Bytes(new
                {
                    schema = 1, product, appId = AppId, setupName = Setup,
                    version = Version, previousVersion = prior, nonce, phase
                }));
            async Task<bool> Committed(string prior = Previous, int pid = Pid)
            {
                try { return await InstalledUpdate.VerifyCommittedFilterStateAsync(root, nonce, Version, prior, pid, CancellationToken.None); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException)
                { return false; }
            }
            Phase("prepared");
            check(!InstalledUpdate.WriteInstalledStartupAcknowledgement(root, nonce, Version, Pid) && !File.Exists(healthy),
                "ACK не создаётся до validating");
            Phase("validating", "OtherProduct");
            check(!InstalledUpdate.WriteInstalledStartupAcknowledgement(root, nonce, Version, Pid) && !File.Exists(healthy),
                "ACK чужого продукта отклонён");
            Phase("validating", prior: Version);
            check(!InstalledUpdate.WriteInstalledStartupAcknowledgement(root, nonce, Version, Pid),
                "Неверная прежняя версия ACK отклонена");
            Phase("validating");
            check(!InstalledUpdate.WriteInstalledStartupAcknowledgement(root, "../escape", Version, Pid),
                "ACK не принимает путь вместо nonce");
            check(!InstalledUpdate.WriteInstalledStartupAcknowledgement(root, nonce, "0.1.18", Pid),
                "ACK другой версии отклонён");
            check(InstalledUpdate.WriteInstalledStartupAcknowledgement(root, nonce, Version, Pid) &&
                  !InstalledUpdate.WriteInstalledStartupAcknowledgement(root, nonce, Version, Pid),
                "Новый ACK записан единожды атомарно");
            using (var receipt = JsonDocument.Parse(File.ReadAllBytes(healthy)))
                check(receipt.RootElement.GetProperty("pid").GetInt32() == Pid &&
                      receipt.RootElement.GetProperty("nonce").GetString() == nonce,
                    "ACK привязан к конкретному PID и nonce");

            WritePair(root, Previous, [1, 2, 3]);
            WritePair(root, Version, [4, 5, 6]);
            check(!await Committed(), "Даже две исправные пары и ACK в validating не разрешают запуск фильтрации");
            Phase("committed");
            check(await Committed(), "Зафиксированная стадия и обе проверенные пары разрешают фильтрацию");
            check(!await Committed(pid: Pid + 1) && !await Committed("0.1.15"),
                "Чужой PID или прежняя версия не разрешают фильтрацию");
            Phase("rolled_back");
            check(!await Committed(), "Стадия отката не разрешает запуск фильтрации");
            Phase("committed");
            string oldSetup = Path.Combine(root, Previous, Setup);
            File.WriteAllBytes(oldSetup, [9, 9, 9]);
            check(!await Committed(), "Повреждённая предыдущая пара блокирует кандидата");
            WritePair(root, Previous, [1, 2, 3]);
            File.Delete(transaction);
            File.Delete(healthy);
            Directory.Delete(stage);
            check(await Committed(), "После штатного удаления stage обе точные пары позволяют фильтрацию");
            File.Delete(oldSetup);
            check(!await Committed(), "Удалённый stage сам по себе не доказывает завершение");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void WritePair(string root, string version, byte[] bytes)
    {
        string directory = Path.Combine(root, version);
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, Setup), bytes);
        File.WriteAllBytes(Path.Combine(directory, "receipt.json"), JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = 1, product = Product, appId = AppId, setupName = Setup, version,
            byteSize = bytes.LongLength, sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
            sourceTag = "v" + version, assetName = Setup, digestSource = "github-api"
        }));
    }
}
