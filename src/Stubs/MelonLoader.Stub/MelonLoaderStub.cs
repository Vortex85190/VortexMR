using System;

namespace MelonLoader
{
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
    public sealed class MelonInfoAttribute : Attribute
    {
        public MelonInfoAttribute(Type type, string name, string version, string author, string downloadLink = null) { }
    }

    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class MelonGameAttribute : Attribute
    {
        public MelonGameAttribute(string developer = null, string name = null) { }
    }

    public abstract class MelonMod
    {
        public virtual void OnInitializeMelon() { }
        public virtual void OnApplicationStart() { }
        public virtual void OnApplicationQuit() { }
    }
}
