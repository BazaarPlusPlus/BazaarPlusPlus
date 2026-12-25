#include <mono/jit/jit.h>
#include <mono/metadata/assembly.h>
#include <mono/metadata/exception.h>

extern void *mono_aot_module_mscorlib_info, *mono_aot_module_Caller_info;
static void (*throw_managed)(void);
// Internal calls retain managed field offsets but use an indirect 24-byte native ABI.
typedef struct { int64_t a; int32_t b; uint8_t c, d; int64_t padding; } Payload;
_Static_assert(sizeof(Payload) == 24, "native struct size");

static Payload echo(Payload value) {
    return (Payload){value.a + 1, -value.b, !value.c, !value.d};
}
static void fail(void) {
    mono_raise_exception(mono_get_exception_invalid_operation("icall"));
}
static void callback(void) {
    throw_managed();
}
int main(void) {
    mono_aot_register_module((void **)mono_aot_module_mscorlib_info);
    mono_aot_register_module((void **)mono_aot_module_Caller_info);
    mono_jit_set_aot_mode(MONO_AOT_MODE_INTERP);
    mono_set_assemblies_path(".");
    MonoDomain *domain = mono_jit_init_version("test", "v4.0.30319");
    mono_add_internal_call("Native::Echo", echo);
    mono_add_internal_call("Native::Fail", fail);
    mono_add_internal_call("Native::Callback", callback);
    MonoAssembly *assembly = mono_domain_assembly_open(domain, "Caller.dll");
    MonoClass *klass = mono_class_from_name(mono_assembly_get_image(assembly), "", "Caller");
    throw_managed = mono_compile_method(mono_class_get_method_from_name(klass, "ThrowManaged", 0));
    MonoObject *exception = NULL;
    MonoObject *result = mono_runtime_invoke(mono_class_get_method_from_name(klass, "Run", 0), NULL, NULL, &exception);
    if (exception) { mono_print_unhandled_exception(exception); return 10; }
    return *(int *)mono_object_unbox(result);
}
