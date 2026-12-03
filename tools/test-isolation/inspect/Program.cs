using System;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

using var pe = new PEReader(File.OpenRead(args[0]));
MetadataReader reader = pe.GetMetadataReader();
foreach (TypeDefinitionHandle handle in reader.TypeDefinitions)
{
    TypeDefinition type = reader.GetTypeDefinition(handle);
    string name = reader.GetString(type.Name);
    if (args.Length > 1 ? !name.Contains(args[1], StringComparison.OrdinalIgnoreCase) : name is not ("ControllerHelper" or "Controller")) continue;
    Console.WriteLine(reader.GetString(type.Namespace) + "." + name);
    foreach (FieldDefinitionHandle fieldHandle in type.GetFields())
    {
        FieldDefinition field = reader.GetFieldDefinition(fieldHandle);
        string fieldName = reader.GetString(field.Name);
        if (!fieldName.StartsWith("Native", StringComparison.Ordinal)) Console.WriteLine("FIELD " + fieldName);
    }
    foreach (MethodDefinitionHandle methodHandle in type.GetMethods())
    {
        MethodDefinition method = reader.GetMethodDefinition(methodHandle);
        string methodName = reader.GetString(method.Name);
        if (args.Length < 2 && methodName is not ("GetJoysticks" or "get_Joysticks" or "set_enabled" or "get_enabled")) continue;
        Console.WriteLine(name + "." + methodName + " " + Convert.ToHexString(reader.GetBlobBytes(method.Signature)));
    }
}
foreach (TypeReferenceHandle handle in reader.TypeReferences)
{
    var reference = reader.GetTypeReference(handle);
    string name = reader.GetString(reference.Name);
    if (System.Reflection.Metadata.Ecma335.MetadataTokens.GetRowNumber(handle) == 6 || name.Contains("Enumerable", StringComparison.Ordinal) || name.Contains("IList", StringComparison.Ordinal))
        Console.WriteLine("ref " + System.Reflection.Metadata.Ecma335.MetadataTokens.GetRowNumber(handle) + " " + reader.GetString(reference.Namespace) + "." + name);
}
