using System.Reflection;

namespace Artmann.Net.Tests
{
    public class PublicApiTests
    {
        private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        // MessagePack is how the session writes its own messages; a game doesn't have to know.
        [Test]
        public void No_Public_Member_Shows_A_MessagePack_Type()
        {
            var shown = typeof(HostSession).Assembly.GetExportedTypes()
                .SelectMany(type => TypesIn(type).Where(IsMessagePack).Select(used => $"{type.Name}: {used}"));

            Assert.That(shown, Is.Empty);
        }

        private static IEnumerable<Type> TypesIn(Type type)
        {
            var bases = type.GetInterfaces().Append(type.BaseType);
            var fields = type.GetFields(Declared).Where(f => f.IsPublic || f.IsFamily || f.IsFamilyOrAssembly).Select(f => f.FieldType);
            var methods = type.GetMembers(Declared).OfType<MethodBase>().Where(m => m.IsPublic || m.IsFamily || m.IsFamilyOrAssembly).ToList();
            var parameters = methods.SelectMany(m => m.GetParameters()).Select(p => p.ParameterType);
            var results = methods.OfType<MethodInfo>().Select(m => m.ReturnType);
            return bases.Concat(fields).Concat(parameters).Concat(results).Where(used => used != null);
        }

        // Its full name holds the names of its type arguments too.
        private static bool IsMessagePack(Type type)
        {
            return type.ToString().Contains("MessagePack.");
        }
    }
}
