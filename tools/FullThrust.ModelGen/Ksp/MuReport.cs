namespace FullThrust.ModelGen.Ksp;

public static class MuReport {

    public static void Print(string path, int depth) {

        var file = MuFile.Load(path);

        Console.WriteLine($"{file.Name} (version {file.Version}): {file.Materials.Count} materials, {file.Textures.Count} textures");

        for (var i = 0; i < file.Materials.Count; i++) {

            var material = file.Materials[i];

            Console.WriteLine($"  material {i} '{material.Name}' [{material.Shader}]");

            foreach (var (name, slot) in material.Textures) {

                Console.WriteLine($"    {name} = {(slot.Texture >= 0 && slot.Texture < file.Textures.Count ? file.Textures[slot.Texture] : "-")} scale {slot.Scale} offset {slot.Offset}");

            }

            foreach (var (name, value) in material.Colors) {

                Console.WriteLine($"    {name} = {value}");

            }

            foreach (var (name, value) in material.Floats) {

                Console.WriteLine($"    {name} = {value}");

            }

        }

        foreach (var (node, clip) in file.Root.Descendants().SelectMany(n => n.Clips.Select(c => (n, c)))) {

            Console.WriteLine($"  clip '{clip.Name}' on {node.Name}");

            foreach (var curve in clip.Curves) {

                Console.WriteLine($"    {curve.Path} {curve.Property}: {string.Join(" ", curve.Keys.Select(k => $"{k.X:F2}={k.Y:F4}"))}");

            }

        }

        Walk(file.Root, 0, depth);

    }

    private static int Triangles(MuObject node) => node.Descendants().Where(n => n.Rendered && n.Mesh is not null).Sum(n => n.Mesh!.Submeshes.Sum(s => s.Length / 3));

    private static void Walk(MuObject node, int level, int depth) {

        var mesh = node.Rendered && node.Mesh is not null ? $" mesh {node.Mesh.Positions.Length}v {node.Mesh.Submeshes.Sum(s => s.Length / 3)}t mats [{string.Join(",", node.Materials)}]" : "";
        var below = node.Children.Count > 0 ? $" ({node.Children.Count} children, {Triangles(node)}t below)" : "";

        Console.WriteLine($"{new string(' ', level * 2)}{node.Name} p={node.Position} r={node.Rotation} s={node.Scale}{mesh}{(node.HasCollider ? " collider" : "")}{below}");

        if (level >= depth) {

            return;

        }

        foreach (var child in node.Children) {

            Walk(child, level + 1, depth);

        }

    }

}
