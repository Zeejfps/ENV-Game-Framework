/* The reference decode for the Vorbis fixtures: libvorbisfile's ov_read_float, unclamped, interleaved in Vorbis's own
 * channel order, written as little-endian float32; and a sidecar of what it found.
 * Build: cc -O2 -I/opt/homebrew/include vorbis-ref.c -L/opt/homebrew/lib -lvorbisfile -lvorbis -logg -o vorbis-ref
 * Use:   vorbis-ref in.ogg out.f32 out.json "<encoder>" "<command that made in.ogg>"
 *        vorbis-ref --version   (the libvorbis it was built with)
 *        vorbis-ref --escape s  (s as a JSON string, to check the escaping)
 * Fails (non-zero) unless both outputs are written whole. */
#include <stdio.h>
#include <string.h>
#include <vorbis/codec.h>
#include <vorbis/vorbisfile.h>

/* A JSON string: quotes, backslashes and every control character escaped. */
static void json_string(FILE *f, const char *s) {
    fputc('"', f);
    for (; *s; s++) {
        unsigned char c = (unsigned char)*s;
        if (c == '"' || c == '\\') { fputc('\\', f); fputc(c, f); }
        else if (c == '\n') fputs("\\n", f);
        else if (c == '\t') fputs("\\t", f);
        else if (c == '\r') fputs("\\r", f);
        else if (c < 0x20) fprintf(f, "\\u%04x", c);
        else fputc(c, f);
    }
    fputc('"', f);
}

static int fail(const char *what, const char *path) {
    fprintf(stderr, "%s: %s\n", what, path);
    return 1;
}

int main(int argc, char **argv) {
    if (argc == 2 && strcmp(argv[1], "--version") == 0) { puts(vorbis_version_string()); return 0; }
    if (argc == 3 && strcmp(argv[1], "--escape") == 0) { json_string(stdout, argv[2]); putchar('\n'); return 0; }
    if (argc != 6) { fprintf(stderr, "usage: vorbis-ref in.ogg out.f32 out.json encoder command\n"); return 2; }
    OggVorbis_File vf;
    if (ov_fopen(argv[1], &vf) != 0) return fail("not a Vorbis file", argv[1]);
    vorbis_info *info = ov_info(&vf, -1);
    FILE *out = fopen(argv[2], "wb");
    if (out == NULL) return fail("can't open", argv[2]);
    long long frames = 0;
    int section;
    for (;;) {
        float **pcm;
        long got = ov_read_float(&vf, &pcm, 4096, &section);
        if (got == 0) break;
        if (got < 0) { fprintf(stderr, "decode error %ld\n", got); return 1; }
        for (long i = 0; i < got; i++)
            for (int c = 0; c < info->channels; c++)
                if (fwrite(&pcm[c][i], sizeof(float), 1, out) != 1) return fail("can't write", argv[2]);
        frames += got;
    }
    if (fclose(out) != 0) return fail("can't write", argv[2]);
    FILE *json = fopen(argv[3], "w");
    if (json == NULL) return fail("can't open", argv[3]);
    fprintf(json, "{\n  \"channels\": %d,\n  \"rate\": %ld,\n  \"frames\": %lld,\n  \"pcm_total\": %lld,\n",
            info->channels, info->rate, frames, (long long)ov_pcm_total(&vf, -1));
    fprintf(json, "  \"order\": \"Vorbis I section 4.3.9\",\n  \"decoder\": ");
    json_string(json, vorbis_version_string());
    fprintf(json, ",\n  \"encoder\": ");
    json_string(json, argv[4]);
    fprintf(json, ",\n  \"made_by\": ");
    json_string(json, argv[5]);
    fprintf(json, "\n}\n");
    if (ferror(json) || fclose(json) != 0) return fail("can't write", argv[3]);
    ov_clear(&vf);
    return 0;
}
