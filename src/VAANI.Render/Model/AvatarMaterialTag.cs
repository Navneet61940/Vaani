namespace VAANI.Render.Model;

/// <summary>
/// What a draw (one primitive) shows, so the hologram pipeline can treat eyes, hair, face, skin and clothes differently.
/// Assigned per primitive by <see cref="VAANI.Render.Vrm.VrmMaterialTagger"/> from material name, mesh name, VRM expression
/// binds and humanoid skin weights (rules documented there). <see cref="Other"/> is honest "not recognised", never a guess.
/// </summary>
public enum AvatarMaterialTag
{
    /// <summary>Not recognised by any rule (props, accessories, robot parts, unknown names).</summary>
    Other = 0,
    /// <summary>Eye surfaces: iris, pupil, eye white, highlight, eye transparency layers.</summary>
    Eye,
    /// <summary>Hair (including back hair, hair tails, ahoge).</summary>
    Hair,
    /// <summary>Face skin and facial details (mouth interior, brows, lashes, eyelines) that are not eyes.</summary>
    Face,
    /// <summary>Body skin (neck, arms, legs, torso skin).</summary>
    Body,
    /// <summary>Clothing, shoes, gloves, worn accessories.</summary>
    Cloth,
}
