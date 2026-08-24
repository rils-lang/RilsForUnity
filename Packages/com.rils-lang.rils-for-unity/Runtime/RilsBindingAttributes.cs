using System;

namespace RilsForUnity
{
    /// Identifies a generated binding provider without requiring Editor-only references in the
    /// project assembly that owns it.
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class RilsGeneratedBindingProviderAttribute : Attribute
    {
        public RilsGeneratedBindingProviderAttribute(Type providerType)
        {
            ProviderType = providerType ?? throw new ArgumentNullException(nameof(providerType));
        }

        public Type ProviderType { get; }
    }

    public interface IRilsGeneratedBindingProvider
    {
        void Install();
    }

    /// Marks a project-local static class as a Rils module.
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class RilsModuleAttribute : Attribute
    {
        public RilsModuleAttribute(string name)
        {
            Name = name;
        }

        public string Name { get; }
    }

    /// Exposes one public static method from a <see cref="RilsModuleAttribute"/> class.
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
    public sealed class RilsExportAttribute : Attribute
    {
        public RilsExportAttribute()
        {
        }

        public RilsExportAttribute(string name)
        {
            Name = name;
        }

        public string? Name { get; }
    }
}
