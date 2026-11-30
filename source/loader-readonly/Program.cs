using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

if (args.Length != 2)
{
    throw new ArgumentException("Usage: LoaderReadOnly <original BepInEx.Core.dll> <output dll>");
}

using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(args[0]);
TypeDefinition configFile = assembly.MainModule.GetType("BepInEx.Configuration.ConfigFile");
MethodDefinition constructor = configFile.Methods.Single(method => method.IsConstructor && !method.IsStatic && method.Parameters.Count == 3);
Instruction autoSave = constructor.Body.Instructions.Single(instruction => instruction.OpCode == OpCodes.Stfld && instruction.Operand is FieldReference field && field.Name == "<SaveOnConfigSet>k__BackingField");
if (autoSave.Previous.OpCode != OpCodes.Ldc_I4_1)
{
    throw new InvalidOperationException("Unexpected automatic-save default; use the original be.793 DLL.");
}
// Bind also saves while loading existing entries, so a prewritten cfg alone
// doesn't make stock BepInEx read-only. Keep explicit Save() available.
autoSave.Previous.OpCode = OpCodes.Ldc_I4_0;

MethodDefinition initializer = configFile.Methods.Single(method => method.IsConstructor && method.IsStatic);
Instruction coreConfig = initializer.Body.Instructions.Single(instruction => instruction.OpCode == OpCodes.Newobj && instruction.Operand is MethodReference method && method.DeclaringType.FullName == configFile.FullName);
if (coreConfig.Previous.OpCode != OpCodes.Ldc_I4_1)
{
    throw new InvalidOperationException("Unexpected initial-save argument; use the original be.793 DLL.");
}
// Don't create BepInEx.cfg either; the package supplies the file to read.
coreConfig.Previous.OpCode = OpCodes.Ldc_I4_0;
assembly.Write(args[1]);
Console.WriteLine("Disabled configuration saves on creation, binding and value changes. Reading and explicit Save() remain available.");
