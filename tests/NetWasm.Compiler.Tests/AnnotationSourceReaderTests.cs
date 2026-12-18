// Copyright (c) 2026 Zion Sati and NetWasm contributors (https://github.com/zion-sati/NetWasm).
// SPDX-License-Identifier: LicenseRef-NetWasm-Community-1.0

using NetWasm.Compiler.Core;
using NetWasm.Compiler.Metadata;
using NetWasm.TestInfrastructure;

namespace NetWasm.Compiler.Tests;

// What the annotation reader gives beyond parameters and fields, read from an assembly the C# compiler wrote: a return
// value's annotation, a generic parameter's, a type declaration's, the list of annotated types, and each form of
// [DynamicDependency]. An attribute of the right name with another constructor fails the build (NW1003).
public sealed class AnnotationSourceReaderTests
{
    private const string Source = """
        using System;
        using System.Diagnostics.CodeAnalysis;
        namespace Read;

        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
        public interface IMarked { }

        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.NonPublicConstructors)]
        public class Marked<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] T, U> { }

        public class Plain { public Plain(int value) { } }

        public static class Members
        {
            [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
            public static Type Returned() => typeof(Plain);

            public static Type NotReturned() => typeof(Plain);

            public static void Generic<U, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] T>() { }

            [DynamicDependency("#ctor(System.Int32)")]
            [DynamicDependency("#ctor", typeof(Plain))]
            [DynamicDependency(".ctor", "Read.Plain", "Read")]
            [DynamicDependency(DynamicallyAccessedMemberTypes.PublicConstructors, typeof(Plain))]
            [DynamicDependency(DynamicallyAccessedMemberTypes.NonPublicConstructors, "Read.Plain", "Read", Condition = "DEBUG")]
            public static void Dependencies() { }
        }
        """;

    [Fact]
    public void ReturnValuesGenericParametersAndTypesGiveTheirAnnotations()
    {
        using var image = new Compiled(Source);
        var reader = new DynamicallyAccessedMembersReaderFactory().Create(image.Snapshot);

        Assert.Equal(1, reader.Read(AnnotationSite.ReturnValue(image.Method("Read.Members", "Returned"))));
        Assert.Equal(0, reader.Read(AnnotationSite.ReturnValue(image.Method("Read.Members", "NotReturned"))));
        Assert.Equal(0, reader.Read(AnnotationSite.GenericParameter(image.Method("Read.Members", "Generic"), 0)));
        Assert.Equal(3, reader.Read(AnnotationSite.GenericParameter(image.Method("Read.Members", "Generic"), 1)));
        // Past the last generic parameter, and on a field, there is none.
        Assert.Equal(0, reader.Read(AnnotationSite.GenericParameter(image.Method("Read.Members", "Generic"), 2)));
        Assert.Equal(-1, reader.Read(AnnotationSite.GenericParameter(image.Type("Read.Marked`2"), 0)));
        Assert.Equal(0, reader.Read(AnnotationSite.GenericParameter(image.Type("Read.Marked`2"), 1)));
        Assert.Equal(0, reader.Read(AnnotationSite.GenericParameter(new(image.Identity, 0x04000001), 0)));
        Assert.Equal(3, reader.Read(AnnotationSite.Type(image.Type("Read.IMarked"))));
        Assert.Equal(4, reader.Read(AnnotationSite.Type(image.Type("Read.Marked`2"))));
        Assert.Equal(0, reader.Read(AnnotationSite.Type(image.Type("Read.Plain"))));
        var types = new AnnotatedTypeFinderFactory().Create(image.Snapshot);
        Assert.Equal([image.Type("Read.IMarked"), image.Type("Read.Marked`2")], types.Find());
        // The list is read once.
        Assert.True(types.Find() == types.Find());
    }

    [Fact]
    public void EachDynamicDependencyFormIsRead()
    {
        using var image = new Compiled(Source);
        var dependencyReader = new DynamicDependencyReaderFactory().Create(image.Snapshot);

        var dependencies = dependencyReader.Read(image.Method("Read.Members", "Dependencies"));

        // A typeof of a type in the same assembly is written without its assembly.
        Assert.Contains(new DynamicDependency("#ctor", 0, "Read.Plain", null), dependencies);
        Assert.Contains(new DynamicDependency("#ctor(System.Int32)", 0, null, null), dependencies);
        Assert.Contains(new DynamicDependency(".ctor", 0, "Read.Plain", "Read"), dependencies);
        Assert.Contains(new DynamicDependency(null, 3, "Read.Plain", null), dependencies);
        // A named argument (Condition) after the fixed ones is left as it is.
        Assert.Contains(new DynamicDependency(null, 4, "Read.Plain", "Read"), dependencies);
        Assert.Equal(5, dependencies.Length);
        Assert.Empty(dependencyReader.Read(image.Method("Read.Members", "Returned")));
        // The runtime's own methods have no definition row.
        Assert.Empty(dependencyReader.Read(new(image.Identity, 0x0A000001)));
    }

    // A library's own DynamicDependencyAttribute is honoured by name, so one with another constructor is a malformed
    // blob (a bool, a second Type, two strings where a third is needed): it names nothing, and the build goes on.
    [Theory]
    [InlineData("bool value")]
    [InlineData("Type first, Type second")]
    [InlineData("string signature, string type")]
    public void ADependencyOfAnotherShapeNamesNothing(string parameters)
    {
        using var image = new Compiled($$"""
            using System;
            namespace System.Diagnostics.CodeAnalysis
            {
                [AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
                internal sealed class DynamicDependencyAttribute : Attribute
                {
                    public DynamicDependencyAttribute({{parameters}}) { }
                }
            }
            namespace Read
            {
                public static class Members
                {
                    [System.Diagnostics.CodeAnalysis.DynamicDependency({{(parameters.StartsWith("bool", StringComparison.Ordinal) ? "true"
                        : parameters.StartsWith("Type", StringComparison.Ordinal) ? "typeof(int), typeof(int)" : "\"a\", \"b\"")}})]
                    public static void Dependencies() { }
                }
            }
            """);
        var dependencyReader = new DynamicDependencyReaderFactory().Create(image.Snapshot);

        Assert.Empty(dependencyReader.Read(image.Method("Read.Members", "Dependencies")));
    }

    // An assembly compiled from source, loaded as the compiler loads one.
    private sealed class Compiled : IDisposable, IManagedAssemblyImageReader
    {
        private readonly TestAssets _assets = TestAssets.Create();
        private readonly ManagedAssembly _assembly;

        internal Compiled(string source)
        {
            var path = _assets.CompileSource("Read", source);
            _assembly = new ManagedAssemblyLoader(this, new ValueTypeDefinitionStackKindResolver(),
                new NativeImportDeclarationReader(), new NativeCallbackDeclarationReader()).Load(path);
            Snapshot = new([_assembly], _assembly.Identity, [.. _assembly.Types.Values], [.. _assembly.Methods.Values], []);
        }

        internal MetadataCompilationSnapshot Snapshot { get; }

        internal AssemblyIdentity Identity => _assembly.Identity;

        internal EntityKey Type(string fullName) => _assembly.Types.Values.Single(type => type.FullName == fullName).Key;

        internal EntityKey Method(string type, string name) =>
            _assembly.Methods.Values.Single(method => method.Name == name && method.DeclaringType == Type(type)).Key;

        public byte[] Read(string path) => File.ReadAllBytes(path);

        public void Dispose()
        {
            _assembly.Dispose();
            _assets.Dispose();
        }
    }
}
