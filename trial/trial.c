/* A throwaway port for the handheld: it proves that a program built on Ubuntu 22.04 runs from the card,
   that its log grows, and that the quit combination ends it. */
#include <stdio.h>
#include <unistd.h>

int main(void)
{
    setvbuf(stdout, NULL, _IONBF, 0);

    /* Stops by itself, so that a quit combination that does not work cannot leave the handheld stuck. */
    for (int line = 1; line <= 600; line++) {
        printf("trial line %d\n", line);
        sleep(1);
    }

    printf("trial over\n");
    return 0;
}
