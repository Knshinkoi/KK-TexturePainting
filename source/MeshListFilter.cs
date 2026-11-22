using System;

namespace ClothingFitPreview
{
    internal enum MeshListCategoryFilter
    {
        All = 0,
        Clothing = 1,
        Accessories = 2,
        Other = 3
    }

    // Filters presentation only. The caller keeps selection state independently
    // so hiding a row never silently deselects its mesh.
    internal static class MeshListFilter
    {
        internal static bool Matches(string meshName, int category, string search, int filter)
        {
            switch ((MeshListCategoryFilter)filter)
            {
                case MeshListCategoryFilter.All:
                    break;
                case MeshListCategoryFilter.Clothing:
                    if (category != 1) return false;
                    break;
                case MeshListCategoryFilter.Accessories:
                    if (category != 2) return false;
                    break;
                case MeshListCategoryFilter.Other:
                    if (category != 0) return false;
                    break;
                default:
                    return false;
            }

            string query = (search ?? string.Empty).Trim();
            return query.Length == 0 || (meshName ?? string.Empty).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
