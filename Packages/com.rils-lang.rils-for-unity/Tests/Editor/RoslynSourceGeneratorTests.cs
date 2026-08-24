#nullable enable
using System.IO;
using System.Linq;
using NUnit.Framework;
using Rils.CSharp;
using UnityEngine;

namespace RilsForUnity.Tests
{
    public sealed class RoslynSourceGeneratorTests
    {
        [Test]
        public void GeneratedStaticModuleManifestAndHandlersExecute()
        {
            UnityGeneratedBindingRegistry.ManifestSnapshot snapshot =
                UnityGeneratedBindingRegistry.GetManifestSnapshots().Single(candidate =>
                    candidate.Id == "roslyn:Assembly-CSharp");
            Assert.That(snapshot.Bytes, Is.Not.Empty);

            using var handles = new UnityObjectHandleTable();
            var runtime = new RilsRuntime();
            var hosts = new RilsHostRegistry(runtime);
            try
            {
                runtime.RegisterHostManifest(snapshot.Bytes);
                Assert.That(UnityGeneratedBindingRegistry.RegisterAll(hosts, handles), Is.True);
                UnityGeneratedBindingRegistry.AllowInstalledCapabilities(hosts);
                hosts.Freeze();

                string sourcePath = Path.Combine(
                    Application.dataPath,
                    "RilsTests/Roslyn/RoslynStaticApi.rils");
                using RilsModule module = runtime.Compile(
                    File.ReadAllText(sourcePath),
                    sourcePath);
                using RilsInstance instance = module.CreateInstance();
                Assert.That(instance.Call("validate_project_static_api").AsBool(), Is.True);
            }
            finally
            {
                runtime.Dispose();
                hosts.Dispose();
            }
        }
    }
}
