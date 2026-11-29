using System;
using System.Configuration;
using System.IO;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rapr.Utils;

namespace Rapr.Tests.Utils
{
    [TestClass]
    public class DriverStoreFactoryTests
    {
        private string testFolder;
        private ApplicationSettingsBase settings;
        private object savedType;
        private object savedLocation;

        [TestInitialize]
        public void SetUp()
        {
            this.settings = (ApplicationSettingsBase)typeof(DriverStoreType).Assembly
                .GetType("Rapr.Properties.Settings")
                .GetProperty("Default", BindingFlags.Static | BindingFlags.Public)
                .GetValue(null);

            this.savedType = this.settings["DriverStoreType"];
            this.savedLocation = this.settings["DriverStoreLocation"];

            this.testFolder = Path.Combine(Path.GetTempPath(), "RaprFactory_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(this.testFolder);
        }

        [TestCleanup]
        public void TearDown()
        {
            this.settings["DriverStoreType"] = this.savedType;
            this.settings["DriverStoreLocation"] = this.savedLocation;
            this.settings.Save();

            if (Directory.Exists(this.testFolder))
            {
                try
                {
                    Directory.Delete(this.testFolder, recursive: true);
                }
                catch
                {
                }
            }
        }

        [TestMethod]
        public void CreateCustomFolderDriverStore_ReturnsCustomFolderStore()
        {
            var store = DriverStoreFactory.CreateCustomFolderDriverStore(this.testFolder);

            Assert.IsNotNull(store);
            Assert.IsInstanceOfType<CustomFolderDriverStore>(store);
            Assert.AreEqual(DriverStoreType.CustomFolder, store.Type);
            Assert.AreEqual(this.testFolder.TrimEnd('\\'), store.OfflineStoreLocation);
        }

        [TestMethod]
        public void CreateDriverStoreFromSettings_ReturnsCustomFolderStore_WhenConfiguredAndFolderExists()
        {
            this.settings["DriverStoreType"] = "CustomFolder";
            this.settings["DriverStoreLocation"] = this.testFolder;

            var store = DriverStoreFactory.CreateDriverStoreFromSettings();

            Assert.IsNotNull(store);
            Assert.IsInstanceOfType<CustomFolderDriverStore>(store);
            Assert.AreEqual(DriverStoreType.CustomFolder, store.Type);
        }

        [TestMethod]
        public void CreateDriverStoreFromSettings_FallsBackToOnline_WhenFolderDoesNotExist()
        {
            this.settings["DriverStoreType"] = "CustomFolder";
            this.settings["DriverStoreLocation"] = Path.Combine(this.testFolder, "DoesNotExist");

            var store = DriverStoreFactory.CreateDriverStoreFromSettings();

            Assert.IsNotNull(store);
            Assert.AreNotEqual(DriverStoreType.CustomFolder, store.Type);
        }

        [TestMethod]
        public void SaveDriverStoreSelection_PersistsCustomFolderSettings()
        {
            var store = new CustomFolderDriverStore(this.testFolder);

            DriverStoreFactory.SaveDriverStoreSelection(store);

            Assert.AreEqual("CustomFolder", this.settings["DriverStoreType"]);
            Assert.AreEqual(this.testFolder.TrimEnd('\\'), this.settings["DriverStoreLocation"]);
        }
    }
}
