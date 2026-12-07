using System;
using System.Collections.Generic;
using DeathWish.Protocol;
using UnityEngine;

namespace DeathWish.Client
{
    [CreateAssetMenu(menuName = "DeathWish/Settings/Character Appearance Catalog")]
    public sealed class CharacterAppearanceCatalog : ScriptableObject
    {
        [Serializable]
        public sealed class Entry
        {
            public CharacterId Id;
            public string DisplayName;
            public string SkillLabel;
            public Color Tint = Color.white;
            public GameObject Model;
        }

        [SerializeField] private Entry[] _characters = Array.Empty<Entry>();
        private static CharacterAppearanceCatalog _catalog;

        public static IReadOnlyList<Entry> Choices
        {
            get
            {
                if (_catalog == null)
                {
                    _catalog = Resources.Load<CharacterAppearanceCatalog>("CharacterAppearances");
                    if (_catalog == null) throw new InvalidOperationException("Missing CharacterAppearances in Resources.");
                }
                return _catalog._characters;
            }
        }

        public static Entry Get(CharacterId id)
        {
            foreach (Entry entry in Choices)
            {
                if (entry.Id == id) return entry;
            }
            throw new InvalidOperationException("Missing appearance for " + id);
        }
    }
}
