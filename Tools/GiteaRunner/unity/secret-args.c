// Keeps secrets out of the process list. Unity takes the account password only as a command
// line argument, and every user of the machine can read command lines with ps.
//
// Preloaded into Unity (LD_PRELOAD), this replaces each argument "@secret-file:<path>" with the
// contents of that file before main() runs. The kernel still shows the original argument.
#define _GNU_SOURCE
#include <dlfcn.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

typedef int (*main_fn)(int, char **, char **);
typedef int (*start_fn)(main_fn, int, char **, void (*)(void), void (*)(void), void (*)(void), void *);

static const char prefix[] = "@secret-file:";

static char *read_secret(const char *path)
{
	FILE *f = fopen(path, "r");
	char *text = NULL;
	size_t size = 0;
	if (!f || getdelim(&text, &size, '\0', f) < 0) {
		fprintf(stderr, "secret-args: cannot read %s\n", path);
		_exit(1);
	}
	fclose(f);
	text[strcspn(text, "\r\n")] = '\0';
	return text;
}

int __libc_start_main(main_fn main, int argc, char **argv, void (*init)(void), void (*fini)(void),
                      void (*rtld_fini)(void), void *stack_end)
{
	for (int i = 1; i < argc; i++)
		if (strncmp(argv[i], prefix, sizeof prefix - 1) == 0)
			argv[i] = read_secret(argv[i] + sizeof prefix - 1);
	unsetenv("LD_PRELOAD"); // not for the compilers Unity starts
	start_fn real = (start_fn)dlsym(RTLD_NEXT, "__libc_start_main");
	return real(main, argc, argv, init, fini, rtld_fini, stack_end);
}
