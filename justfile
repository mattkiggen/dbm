# DotSchema task runner
# Run `just` or `just --list` to see all available recipes.

set shell := ["sh", "-eu", "-c"]

bin_name := "dotschema"
config := "Release"
prefix := env_var_or_default("PREFIX", env_var("HOME") / ".local")
bin_dir := prefix / "bin"
share_dir := prefix / "share" / bin_name
aot_dir := "artifacts/aot"
cli_proj := "src/DotSchema.Cli/DotSchema.Cli.csproj"
bench_proj := "benchmarks/DotSchema.Benchmarks/DotSchema.Benchmarks.csproj"

os_id := if os() == "macos" {
    "osx"
} else if os() == "windows" {
    "win"
} else {
    "linux"
}
arch_id := if arch() == "aarch64" {
    "arm64"
} else {
    "x64"
}
rid := os_id + "-" + arch_id

# List available recipes
default:
    @just --list

# Restore NuGet packages for the solution
restore:
    dotnet restore DotSchema.sln

# Build the entire solution
build:
    dotnet build DotSchema.sln -c {{config}}

# Run all unit and integration tests (optionally pass a vstest filter)
test filter="":
    #!/usr/bin/env sh
    set -eu
    if [ -n "{{filter}}" ]; then
        dotnet test DotSchema.sln -c {{config}} --filter "{{filter}}"
    else
        dotnet test DotSchema.sln -c {{config}}
    fi

# Publish the standalone Native AOT binary to artifacts/aot
publish:
    dotnet publish {{cli_proj}} -c {{config}} -r {{rid}} -o {{aot_dir}}

# Build and install the Native AOT binary and companion native libs
install: publish
    #!/usr/bin/env sh
    set -eu
    mkdir -p "{{share_dir}}" "{{bin_dir}}"
    rm -rf "{{share_dir}}"/*
    cp "{{aot_dir}}/{{bin_name}}" "{{share_dir}}/{{bin_name}}"
    chmod +x "{{share_dir}}/{{bin_name}}"
    for lib in "{{aot_dir}}"/*.dylib "{{aot_dir}}"/*.so "{{aot_dir}}"/*.dll; do
        if [ -f "$lib" ]; then
            cp "$lib" "{{share_dir}}/"
        fi
    done
    ln -sf "{{share_dir}}/{{bin_name}}" "{{bin_dir}}/{{bin_name}}"
    echo "Installed {{bin_name}} -> {{share_dir}}/{{bin_name}}"
    echo "Symlink: {{bin_dir}}/{{bin_name}}"
    echo "Version: $({{bin_dir}}/{{bin_name}} --version)"
    case ":${PATH}:" in
        *":{{bin_dir}}:"*) ;;
        *)
            echo ""
            echo "Note: {{bin_dir}} is not currently in your PATH."
            echo "Add it with: export PATH=\"{{bin_dir}}:\$PATH\""
            ;;
    esac

# Uninstall the binary symlink and installed files
uninstall:
    #!/usr/bin/env sh
    set -eu
    removed=0
    if [ -e "{{bin_dir}}/{{bin_name}}" ] || [ -L "{{bin_dir}}/{{bin_name}}" ]; then
        rm -f "{{bin_dir}}/{{bin_name}}"
        echo "Removed {{bin_dir}}/{{bin_name}}"
        removed=1
    fi
    if [ -d "{{share_dir}}" ]; then
        rm -rf "{{share_dir}}"
        echo "Removed {{share_dir}}"
        removed=1
    fi
    if [ "$removed" -eq 0 ]; then
        echo "{{bin_name}} is not installed under {{prefix}}"
    fi

# Uninstall and cleanly reinstall the Native AOT binary
reinstall: uninstall install

# Show whether dotschema is installed and inspect its target and version
status:
    #!/usr/bin/env sh
    set -eu
    target="{{bin_dir}}/{{bin_name}}"
    if [ ! -e "$target" ] && [ ! -L "$target" ]; then
        echo "{{bin_name}} is not installed at $target"
        exit 0
    fi
    echo "Path: $target"
    if [ -L "$target" ]; then
        real="$(readlink "$target")"
        echo "Target: $real"
    else
        real="$target"
    fi
    if [ -f "$real" ]; then
        echo "Size: $(ls -lh "$real" | awk '{print $5}')"
        echo "Version: $("$target" --version)"
    else
        echo "Status: broken symlink (missing $real)"
    fi
    if command -v "{{bin_name}}" >/dev/null 2>&1; then
        echo "In PATH: $(command -v "{{bin_name}}")"
    else
        echo "In PATH: no ({{bin_dir}} is not in PATH)"
    fi

# Run dotschema via dotnet run
run *args:
    dotnet run --project {{cli_proj}} -c {{config}} -- {{args}}

# Run the published Native AOT binary directly
run-aot *args:
    ./{{aot_dir}}/{{bin_name}} {{args}}

# Build and run the benchmark suite (uses the published AOT binary if present)
bench *args:
    #!/usr/bin/env sh
    set -eu
    dotnet build {{bench_proj}} -c {{config}}
    if [ -x "{{aot_dir}}/{{bin_name}}" ]; then
        dotnet run --no-build -c {{config}} --project {{bench_proj}} -- --aot-binary "{{aot_dir}}/{{bin_name}}" {{args}}
    else
        dotnet run --no-build -c {{config}} --project {{bench_proj}} -- {{args}}
    fi

# Run build, test, and Native AOT publish checks
check: build test publish

# Clean build outputs and published artifacts
clean:
    dotnet clean DotSchema.sln -c {{config}}
    rm -rf artifacts
