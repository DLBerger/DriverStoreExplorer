using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rapr.Utils;

namespace Rapr.Tests.Utils
{
    [TestClass]
    public class CustomFolderDriverStoreTests
    {
        private string testRoot;

        [TestInitialize]
        public void SetUp()
        {
            this.testRoot = Path.Combine(Path.GetTempPath(), "RaprTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(this.testRoot);
        }

        [TestCleanup]
        public void TearDown()
        {
            if (Directory.Exists(this.testRoot))
            {
                try
                {
                    Directory.Delete(this.testRoot, recursive: true);
                }
                catch
                {
                }
            }
        }

        private static string CreateInfContent(
            string provider = "TestProvider",
            string className = "Net",
            string version = "1.0.0.0",
            string date = "01/01/2021",
            bool includeWinPEBootFlag = false)
        {
            string bootFlag = includeWinPEBootFlag ? "BootFlags=0x80\r\n" : string.Empty;
            return $@"
[Version]
Signature=""$Windows NT$""
Class={className}
ClassGuid={{4d36e972-e325-11ce-bfc1-08002be10318}}
Provider=%ProviderName%
DriverVer={date},{version}

{bootFlag}

[Strings]
ProviderName=""{provider}""
";
        }

        private string CreateDriverPackageSubfolder(
            string folderName,
            string infFileName,
            string infContent)
        {
            string packageDir = Path.Combine(this.testRoot, folderName);
            Directory.CreateDirectory(packageDir);
            string infPath = Path.Combine(packageDir, infFileName);
            File.WriteAllText(infPath, infContent);
            return infPath;
        }

        [TestMethod]
        public void Constructor_ThrowsOnNullOrEmpty()
        {
            Assert.ThrowsExactly<ArgumentException>(() => new CustomFolderDriverStore(null));
            Assert.ThrowsExactly<ArgumentException>(() => new CustomFolderDriverStore(string.Empty));
        }

        [TestMethod]
        public void Constructor_ThrowsOnNonexistentDirectory()
        {
            Assert.ThrowsExactly<DirectoryNotFoundException>(() => new CustomFolderDriverStore(Path.Combine(this.testRoot, "NonexistentDir")));
        }

        [TestMethod]
        public void Properties_MatchCustomFolderCapabilities()
        {
            var store = new CustomFolderDriverStore(this.testRoot);

            Assert.AreEqual(DriverStoreType.CustomFolder, store.Type);
            Assert.AreEqual(this.testRoot.TrimEnd('\\'), store.OfflineStoreLocation);
            Assert.IsFalse(store.SupportAddInstall);
            Assert.IsFalse(store.SupportForceDeletion);
            Assert.IsTrue(store.SupportDeviceNameColumn);
            Assert.IsTrue(store.SupportExportDriver);
            Assert.IsTrue(store.SupportExportAllDrivers);
        }

        [TestMethod]
        public void EnumeratePackages_ReturnsEmptyList_WhenFolderEmpty()
        {
            var store = new CustomFolderDriverStore(this.testRoot);
            var packages = store.EnumeratePackages();

            Assert.IsNotNull(packages);
            Assert.AreEqual(0, packages.Count);
        }

        [TestMethod]
        public void EnumeratePackages_SkipsRootLevelInfFiles()
        {
            File.WriteAllText(Path.Combine(this.testRoot, "root.inf"), CreateInfContent());

            var store = new CustomFolderDriverStore(this.testRoot);
            var packages = store.EnumeratePackages();

            Assert.AreEqual(0, packages.Count);
        }

        [TestMethod]
        public void EnumeratePackages_ParsesSubfolderDriverPackage()
        {
            this.CreateDriverPackageSubfolder(
                "MyNetDriver",
                "netdriver.inf",
                CreateInfContent(provider: "Contoso", className: "Net", version: "2.1.0.0", date: "05/10/2022"));

            var store = new CustomFolderDriverStore(this.testRoot);
            var packages = store.EnumeratePackages();

            Assert.AreEqual(1, packages.Count);
            var entry = packages[0];
            Assert.AreEqual("netdriver.inf", entry.DriverInfName);
            Assert.AreEqual("Contoso", entry.DriverPkgProvider);
            Assert.IsFalse(string.IsNullOrEmpty(entry.DriverClass));
            Assert.AreEqual(new Version("2.1.0.0"), entry.DriverVersion);
            Assert.AreEqual(new DateTime(2022, 5, 10), entry.DriverDate.Date);
            Assert.AreEqual(true, entry.WinPEDriver);
            Assert.AreEqual("MyNetDriver", entry.DriverFolderName);
        }

        [TestMethod]
        public void AddDriver_ReturnsFailed_WhenFileNotFound()
        {
            var store = new CustomFolderDriverStore(this.testRoot);
            var result = store.AddDriver(Path.Combine(this.testRoot, "nonexistent.inf"), false);

            Assert.AreEqual(AddDriverResult.Failed, result);
        }

        [TestMethod]
        public void AddDriver_ReturnsFailed_WhenNotInfExtension()
        {
            string txtFile = Path.Combine(this.testRoot, "dummy.txt");
            File.WriteAllText(txtFile, "hello");

            var store = new CustomFolderDriverStore(this.testRoot);
            var result = store.AddDriver(txtFile, false);

            Assert.AreEqual(AddDriverResult.Failed, result);
        }

        [TestMethod]
        public void AddDriver_CopiesExternalPackage_AndReturnsAdded()
        {
            string externalDir = Path.Combine(Path.GetTempPath(), "RaprExternal_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(externalDir);
            try
            {
                string infPath = Path.Combine(externalDir, "sample.inf");
                File.WriteAllText(infPath, CreateInfContent(provider: "VendorA", className: "Net", version: "1.0.0.0"));

                var store = new CustomFolderDriverStore(this.testRoot);
                var result = store.AddDriver(infPath, false);

                Assert.AreEqual(AddDriverResult.Added, result);

                var packages = store.EnumeratePackages();
                Assert.AreEqual(1, packages.Count);
                Assert.AreEqual("sample.inf", packages[0].DriverInfName);
            }
            finally
            {
                if (Directory.Exists(externalDir))
                {
                    Directory.Delete(externalDir, recursive: true);
                }
            }
        }

        [TestMethod]
        public void AddDriver_ReturnsSkipped_WhenSameVersionAlreadyPresent()
        {
            string externalDir = Path.Combine(Path.GetTempPath(), "RaprExternal_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(externalDir);
            try
            {
                string infPath = Path.Combine(externalDir, "sample.inf");
                File.WriteAllText(infPath, CreateInfContent(provider: "VendorA", className: "Net", version: "1.0.0.0", date: "01/01/2021"));

                var store = new CustomFolderDriverStore(this.testRoot);
                var firstResult = store.AddDriver(infPath, false);
                Assert.AreEqual(AddDriverResult.Added, firstResult);

                // Add same package again
                var secondResult = store.AddDriver(infPath, false);
                Assert.AreEqual(AddDriverResult.Skipped, secondResult);
            }
            finally
            {
                if (Directory.Exists(externalDir))
                {
                    Directory.Delete(externalDir, recursive: true);
                }
            }
        }

        [TestMethod]
        public void AddDriver_ReplacesOlderVersionWithNewerVersion()
        {
            string externalDir1 = Path.Combine(Path.GetTempPath(), "RaprExt1_" + Guid.NewGuid().ToString("N"));
            string externalDir2 = Path.Combine(Path.GetTempPath(), "RaprExt2_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(externalDir1);
            Directory.CreateDirectory(externalDir2);
            try
            {
                string infPath1 = Path.Combine(externalDir1, "sample.inf");
                File.WriteAllText(infPath1, CreateInfContent(provider: "VendorA", className: "Net", version: "1.0.0.0", date: "01/01/2021"));

                string infPath2 = Path.Combine(externalDir2, "sample.inf");
                File.WriteAllText(infPath2, CreateInfContent(provider: "VendorA", className: "Net", version: "2.0.0.0", date: "01/01/2022"));

                var store = new CustomFolderDriverStore(this.testRoot);
                var res1 = store.AddDriver(infPath1, false);
                Assert.AreEqual(AddDriverResult.Added, res1);

                var res2 = store.AddDriver(infPath2, false);
                Assert.AreEqual(AddDriverResult.Added, res2);

                var packages = store.EnumeratePackages();
                Assert.AreEqual(1, packages.Count);
                Assert.AreEqual(new Version("2.0.0.0"), packages[0].DriverVersion);
            }
            finally
            {
                if (Directory.Exists(externalDir1)) Directory.Delete(externalDir1, recursive: true);
                if (Directory.Exists(externalDir2)) Directory.Delete(externalDir2, recursive: true);
            }
        }

        [TestMethod]
        public void DeleteDriver_RemovesPackageFolder()
        {
            this.CreateDriverPackageSubfolder(
                "ToDeleteDir",
                "test.inf",
                CreateInfContent());

            var store = new CustomFolderDriverStore(this.testRoot);
            var packages = store.EnumeratePackages();
            Assert.AreEqual(1, packages.Count);

            bool deleted = store.DeleteDriver(packages[0], forceDelete: false);
            Assert.IsTrue(deleted);

            var remaining = store.EnumeratePackages();
            Assert.AreEqual(0, remaining.Count);
        }

        [TestMethod]
        public void DeleteDriver_ReturnsFalse_WhenPathOutsideCustomFolder()
        {
            var store = new CustomFolderDriverStore(this.testRoot);
            var fakeEntry = new DriverStoreEntry
            {
                DriverInfName = "test.inf",
                DriverFolderLocation = @"C:\Windows\System32\DriverStore\FileRepository\fake",
            };

            bool deleted = store.DeleteDriver(fakeEntry, false);
            Assert.IsFalse(deleted);
        }

        [TestMethod]
        [DoNotParallelize]
        [DataRow(true)]
        [DataRow(false)]
        public void ExportDriver_CopiesPackageToDestination(bool bareDriverOnly)
        {
            var settings = (System.Configuration.ApplicationSettingsBase)typeof(DriverStoreEntry).Assembly
                .GetType("Rapr.Properties.Settings")
                .GetProperty("Default", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public)
                .GetValue(null);
            object previous = settings["OnlyExportBareDriver"];
            settings["OnlyExportBareDriver"] = bareDriverOnly;

            this.CreateDriverPackageSubfolder(
                "ExportSource",
                "export.inf",
                CreateInfContent());

            string exportDest = Path.Combine(Path.GetTempPath(), "RaprExport_" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new CustomFolderDriverStore(this.testRoot);
                var packages = store.EnumeratePackages();
                Assert.AreEqual(1, packages.Count);

                string expectedFolder = DriverStoreEntry.GetUniqueExportFolderPath(packages[0], exportDest, bareDriverOnly);
                bool success = store.ExportDriver(packages[0], exportDest);
                Assert.IsTrue(success);

                string exportedInf = Path.Combine(expectedFolder, "export.inf");
                Assert.IsTrue(File.Exists(exportedInf));
            }
            finally
            {
                settings["OnlyExportBareDriver"] = previous;
                if (Directory.Exists(exportDest))
                {
                    Directory.Delete(exportDest, recursive: true);
                }
            }
        }

        [TestMethod]
        [DoNotParallelize]
        [DataRow(true)]
        [DataRow(false)]
        public void ExportAllDrivers_CopiesAllPackagesToDestination(bool bareDriverOnly)
        {
            var settings = (System.Configuration.ApplicationSettingsBase)typeof(DriverStoreEntry).Assembly
                .GetType("Rapr.Properties.Settings")
                .GetProperty("Default", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public)
                .GetValue(null);
            object previous = settings["OnlyExportBareDriver"];
            settings["OnlyExportBareDriver"] = bareDriverOnly;

            this.CreateDriverPackageSubfolder("Pkg1", "pkg1.inf", CreateInfContent(provider: "Vendor1"));
            this.CreateDriverPackageSubfolder("Pkg2", "pkg2.inf", CreateInfContent(provider: "Vendor2"));

            string exportDest = Path.Combine(Path.GetTempPath(), "RaprExportAll_" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new CustomFolderDriverStore(this.testRoot);
                var packages = store.EnumeratePackages();
                var expectedPaths = packages
                    .Select(p => Path.Combine(DriverStoreEntry.GetUniqueExportFolderPath(p, exportDest, bareDriverOnly), p.DriverInfName))
                    .ToList();

                bool success = store.ExportAllDrivers(exportDest);
                Assert.IsTrue(success);

                foreach (string expectedInf in expectedPaths)
                {
                    Assert.IsTrue(File.Exists(expectedInf), $"Expected exported INF at {expectedInf}");
                }
            }
            finally
            {
                settings["OnlyExportBareDriver"] = previous;
                if (Directory.Exists(exportDest))
                {
                    Directory.Delete(exportDest, recursive: true);
                }
            }
        }

        [TestMethod]
        public void ExportDriver_SkipsDuplicate_WhenIdenticalFilesAlreadyExist()
        {
            this.CreateDriverPackageSubfolder("DupSource", "dup.inf", CreateInfContent());
            string exportDest = Path.Combine(Path.GetTempPath(), "RaprDupSkip_" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new CustomFolderDriverStore(this.testRoot);
                var packages = store.EnumeratePackages();
                Assert.AreEqual(1, packages.Count);

                string expectedFolder = DriverStoreEntry.GetUniqueExportFolderPath(packages[0], exportDest);
                Assert.IsTrue(store.ExportDriver(packages[0], exportDest));
                Assert.IsTrue(store.ExportDriver(packages[0], exportDest));

                Assert.IsTrue(Directory.Exists(expectedFolder));
                Assert.IsFalse(Directory.Exists(expectedFolder + "_1"));
            }
            finally
            {
                if (Directory.Exists(exportDest))
                {
                    Directory.Delete(exportDest, recursive: true);
                }
            }
        }

        [TestMethod]
        public void ExportDriver_CreatesUniqueFolder_WhenFilesDiffer()
        {
            string infPath = this.CreateDriverPackageSubfolder("DiffSource", "diff.inf", CreateInfContent());
            string extraFile = Path.Combine(Path.GetDirectoryName(infPath), "payload.sys");
            File.WriteAllText(extraFile, "v1");

            string exportDest = Path.Combine(Path.GetTempPath(), "RaprDupDiff_" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new CustomFolderDriverStore(this.testRoot);
                var packages = store.EnumeratePackages();
                Assert.AreEqual(1, packages.Count);

                string firstFolder = DriverStoreEntry.GetUniqueExportFolderPath(packages[0], exportDest);
                Assert.IsTrue(store.ExportDriver(packages[0], exportDest));
                Assert.IsTrue(Directory.Exists(firstFolder));

                // Modify payload file so exported directory differs from source
                File.WriteAllText(extraFile, "v2-modified");
                Assert.IsTrue(store.ExportDriver(packages[0], exportDest));

                Assert.IsTrue(Directory.Exists(firstFolder + "_1"));
                Assert.AreEqual("v1", File.ReadAllText(Path.Combine(firstFolder, "payload.sys")));
                Assert.AreEqual("v2-modified", File.ReadAllText(Path.Combine(firstFolder + "_1", "payload.sys")));
            }
            finally
            {
                if (Directory.Exists(exportDest))
                {
                    Directory.Delete(exportDest, recursive: true);
                }
            }
        }
    }
}
