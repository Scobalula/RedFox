using System.Runtime.InteropServices;
using RedFox.Graphics3D.Rendering;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;

namespace RedFox.Graphics3D.Vulkan;

/// <summary>
/// A shader program and its fixed-function state. Vulkan pipelines are built on demand for each render target format.
/// </summary>
public sealed unsafe class VulkanPipelineState : IGpuPipelineState
{
    private const int FirstStorageBinding = 32;

    private readonly VulkanGraphicsDevice _device;
    private readonly Dictionary<VulkanPipelineKey, Pipeline> _pipelines = [];
    private readonly Dictionary<string, int> _attributeLocations = new(StringComparer.Ordinal);
    private readonly ShaderModule _vertexModule;
    private readonly ShaderModule _fragmentModule;
    private readonly ShaderModule _computeModule;
    private readonly VertexAttribute[] _attributes = [];
    private readonly HashSet<int> _vertexInputLocations = [];
    private readonly CullMode _cullMode;
    private readonly bool _wireframe;
    private readonly RedFox.Graphics3D.Rendering.BlendFactor _sourceBlendFactor;
    private readonly RedFox.Graphics3D.Rendering.BlendFactor _destinationBlendFactor;
    private readonly RedFox.Graphics3D.Rendering.BlendOp _blendOperation;
    private readonly CompareFunc _depthCompareFunc;
    private readonly bool _alphaToCoverage;
    private Pipeline _computePipeline;

    /// <summary>
    /// Gets the descriptor set layout.
    /// </summary>
    public DescriptorSetLayout SetLayout { get; }

    /// <summary>
    /// Gets the pipeline layout.
    /// </summary>
    public PipelineLayout Layout { get; }

    /// <summary>
    /// Gets the default uniform blocks of each stage.
    /// </summary>
    public List<VulkanUniformBlock> UniformBlocks { get; } = [];

    /// <summary>
    /// Gets the samplers the pipeline reads.
    /// </summary>
    public List<VulkanSamplerBinding> Samplers { get; } = [];

    /// <summary>
    /// Gets the storage buffers by buffer slot, mapped to their descriptor binding.
    /// </summary>
    public Dictionary<int, int> StorageBuffers { get; } = [];

    /// <summary>
    /// Gets the vertex attributes.
    /// </summary>
    public ReadOnlySpan<VertexAttribute> Attributes => _attributes;

    /// <summary>
    /// Gets whether the pipeline is a compute pipeline.
    /// </summary>
    public bool IsCompute { get; }

    /// <summary>
    /// Gets whether blending is enabled.
    /// </summary>
    public bool BlendEnabled { get; }

    /// <summary>
    /// Gets whether the depth test is enabled.
    /// </summary>
    public bool DepthTest { get; }

    /// <summary>
    /// Gets whether depth is written.
    /// </summary>
    public bool DepthWrite { get; }

    /// <summary>
    /// Gets whether alpha to coverage is requested.
    /// </summary>
    public bool AlphaToCoverage => _alphaToCoverage;

    /// <summary>
    /// Gets the primitive topology.
    /// </summary>
    public RedFox.Graphics3D.Rendering.PrimitiveTopology Topology { get; }

    /// <inheritdoc />
    public bool IsDisposed { get; private set; }

    /// <summary>
    /// Initializes a new graphics instance of the <see cref="VulkanPipelineState"/> class.
    /// </summary>
    /// <param name="device">The owning device.</param>
    /// <param name="vertexShader">The vertex shader.</param>
    /// <param name="fragmentShader">The fragment shader.</param>
    /// <param name="attributes">The vertex attributes, one buffer slot each.</param>
    /// <param name="cullMode">The cull mode.</param>
    /// <param name="wireframe">Whether to rasterize lines.</param>
    /// <param name="blend">Whether to blend.</param>
    /// <param name="sourceBlendFactor">The source blend factor.</param>
    /// <param name="destinationBlendFactor">The destination blend factor.</param>
    /// <param name="blendOperation">The blend operation.</param>
    /// <param name="depthTest">Whether to test depth.</param>
    /// <param name="depthWrite">Whether to write depth.</param>
    /// <param name="depthCompareFunc">The depth compare function.</param>
    /// <param name="topology">The primitive topology.</param>
    /// <param name="alphaToCoverage">Whether to use alpha to coverage.</param>
    public VulkanPipelineState(VulkanGraphicsDevice device, VulkanShader vertexShader, VulkanShader fragmentShader, ReadOnlySpan<VertexAttribute> attributes, CullMode cullMode, bool wireframe, bool blend, RedFox.Graphics3D.Rendering.BlendFactor sourceBlendFactor, RedFox.Graphics3D.Rendering.BlendFactor destinationBlendFactor, RedFox.Graphics3D.Rendering.BlendOp blendOperation, bool depthTest, bool depthWrite, CompareFunc depthCompareFunc, RedFox.Graphics3D.Rendering.PrimitiveTopology topology, bool alphaToCoverage)
    {
        _device					= device;
        _attributes				= attributes.ToArray();
        _cullMode				= cullMode;
        _wireframe				= wireframe;
        _sourceBlendFactor		= sourceBlendFactor;
        _destinationBlendFactor	= destinationBlendFactor;
        _blendOperation			= blendOperation;
        _depthCompareFunc		= depthCompareFunc;
        _alphaToCoverage		= alphaToCoverage;
        BlendEnabled			= blend;
        DepthTest				= depthTest;
        DepthWrite				= depthWrite;
        Topology				= topology;

        AddResources(new VulkanShaderReflection(vertexShader.Words, ShaderStageFlags.VertexBit, vertexShader.Name));
        AddResources(new VulkanShaderReflection(fragmentShader.Words, ShaderStageFlags.FragmentBit, fragmentShader.Name));

        SetLayout		= CreateSetLayout();
        Layout			= CreatePipelineLayout();
        _vertexModule	= CreateModule(vertexShader.Words);
        _fragmentModule	= CreateModule(fragmentShader.Words);
    }

    /// <summary>
    /// Initializes a new compute instance of the <see cref="VulkanPipelineState"/> class.
    /// </summary>
    /// <param name="device">The owning device.</param>
    /// <param name="computeShader">The compute shader.</param>
    public VulkanPipelineState(VulkanGraphicsDevice device, VulkanShader computeShader)
    {
        _device		= device;
        IsCompute	= true;

        AddResources(new VulkanShaderReflection(computeShader.Words, ShaderStageFlags.ComputeBit, computeShader.Name));

        SetLayout		= CreateSetLayout();
        Layout			= CreatePipelineLayout();
        _computeModule	= CreateModule(computeShader.Words);
    }

    /// <inheritdoc />
    public bool TryGetBufferSlot(string name, out int slot)
    {
        if (_attributeLocations.TryGetValue(name, out slot))
        {
            return true;
        }

        VulkanSamplerBinding? sampler = Samplers.Find(binding => binding.Name == name);

        if (sampler != null)
        {
            slot = 16 + Samplers.IndexOf(sampler);
            return true;
        }

        slot = -1;
        return false;
    }

    /// <summary>
    /// Gets whether any stage declares a uniform.
    /// </summary>
    /// <param name="name">The uniform name.</param>
    /// <returns><see langword="true"/> when the uniform exists.</returns>
    public bool HasUniform(string name) => UniformBlocks.Exists(block => block.Members.ContainsKey(name));

    /// <summary>
    /// Reads back the value last set for a uniform.
    /// </summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="name">The uniform name.</param>
    /// <param name="value">The value, or the default when no stage declares the uniform.</param>
    /// <returns><see langword="true"/> when a stage declares the uniform.</returns>
    public bool TryGetUniform<T>(string name, out T value) where T : unmanaged
    {
        foreach (VulkanUniformBlock block in UniformBlocks)
        {
            if (block.Members.TryGetValue(name, out VulkanUniformMember member))
            {
                value = MemoryMarshal.Read<T>(block.Data.AsSpan(member.Offset));
                return true;
            }
        }

        value = default;
        return false;
    }

    /// <summary>
    /// Sets a uniform in every stage that declares it. Sampler uniforms take the texture slot to read.
    /// </summary>
    /// <param name="name">The uniform name.</param>
    /// <param name="value">The value bytes.</param>
    public void SetUniform(string name, ReadOnlySpan<byte> value)
    {
        foreach (VulkanUniformBlock block in UniformBlocks)
        {
            block.TrySet(name, value);
        }
    }

    /// <summary>
    /// Sets the texture slot a sampler reads.
    /// </summary>
    /// <param name="name">The sampler name.</param>
    /// <param name="slot">The texture slot.</param>
    /// <returns><see langword="true"/> when the pipeline has the sampler.</returns>
    public bool TrySetSamplerSlot(string name, int slot)
    {
        VulkanSamplerBinding? sampler = Samplers.Find(binding => binding.Name == name);

        if (sampler == null)
        {
            return false;
        }

        sampler.Slot = slot;
        return true;
    }

    /// <summary>
    /// Gets whether the vertex shader reads a vertex input location.
    /// </summary>
    /// <param name="location">The input location.</param>
    /// <returns><see langword="true"/> when the input is read.</returns>
    public bool ReadsVertexInput(int location) => _vertexInputLocations.Contains(location);

    /// <summary>
    /// Gets or builds the Vulkan pipeline for a render state.
    /// </summary>
    /// <param name="key">The render state.</param>
    /// <returns>The pipeline.</returns>
    public Pipeline GetPipeline(VulkanPipelineKey key)
    {
        if (IsCompute)
        {
            return _computePipeline.Handle != 0 ? _computePipeline : _computePipeline = CreateComputePipeline();
        }

        if (!_pipelines.TryGetValue(key, out Pipeline pipeline))
        {
            pipeline = CreateGraphicsPipeline(key);
            _pipelines.Add(key, pipeline);
        }

        return pipeline;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (IsDisposed)
        {
            return;
        }

        IsDisposed = true;

        Pipeline[] pipelines = [.. _pipelines.Values, _computePipeline];
        ShaderModule[] modules = [_vertexModule, _fragmentModule, _computeModule];

        _device.DestroyLater(() =>
        {
            Vk vk = _device.Context.Vk;
            Device device = _device.Context.Device;

            foreach (Pipeline pipeline in pipelines)
            {
                vk.DestroyPipeline(device, pipeline, null);
            }

            foreach (ShaderModule module in modules)
            {
                vk.DestroyShaderModule(device, module, null);
            }

            vk.DestroyPipelineLayout(device, Layout, null);
            vk.DestroyDescriptorSetLayout(device, SetLayout, null);
        });
    }

    private void AddResources(VulkanShaderReflection reflection)
    {
        foreach (VulkanUniformBlock block in reflection.UniformBlocks)
        {
            int index = UniformBlocks.FindIndex(existing => existing.Binding == block.Binding);

            if (index < 0)
            {
                UniformBlocks.Add(block);
            }
            else
            {
                UniformBlocks[index] = UniformBlocks[index] with { Stage = UniformBlocks[index].Stage | block.Stage };
            }
        }

        foreach (VulkanSamplerBinding sampler in reflection.Samplers)
        {
            VulkanSamplerBinding? existing = Samplers.Find(binding => binding.Binding == sampler.Binding);

            if (existing == null)
            {
                Samplers.Add(sampler);
            }
            else if (existing.Name != sampler.Name)
            {
                throw new InvalidOperationException($"Samplers '{existing.Name}' and '{sampler.Name}' share binding {sampler.Binding}. Give each sampler in a pipeline its own binding.");
            }
            else
            {
                existing.Stages |= sampler.Stages;
            }
        }

        foreach (int binding in reflection.StorageBufferBindings)
        {
            StorageBuffers[binding - FirstStorageBinding] = binding;
        }

        foreach ((string name, int location) in reflection.InputLocations)
        {
            _attributeLocations[name] = location;
            _vertexInputLocations.Add(location);
        }
    }

    private DescriptorSetLayout CreateSetLayout()
    {
        List<DescriptorSetLayoutBinding> bindings = [];

        foreach (VulkanUniformBlock block in UniformBlocks)
        {
            bindings.Add(new DescriptorSetLayoutBinding((uint)block.Binding, DescriptorType.UniformBuffer, 1, block.Stage));
        }

        foreach (VulkanSamplerBinding sampler in Samplers)
        {
            bindings.Add(new DescriptorSetLayoutBinding((uint)sampler.Binding, DescriptorType.CombinedImageSampler, 1, sampler.Stages));
        }

        foreach (int binding in StorageBuffers.Values)
        {
            bindings.Add(new DescriptorSetLayoutBinding((uint)binding, DescriptorType.StorageBuffer, 1, IsCompute ? ShaderStageFlags.ComputeBit : ShaderStageFlags.VertexBit));
        }

        DescriptorSetLayoutBinding[] array = [.. bindings];

        fixed (DescriptorSetLayoutBinding* pointer = array)
        {
            DescriptorSetLayoutCreateInfo createInfo = new()
            {
                SType			= StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount	= (uint)array.Length,
                PBindings		= pointer,
            };

            VulkanContext.Check(_device.Context.Vk.CreateDescriptorSetLayout(_device.Context.Device, in createInfo, null, out DescriptorSetLayout layout), "create a descriptor set layout");
            return layout;
        }
    }

    private PipelineLayout CreatePipelineLayout()
    {
        DescriptorSetLayout setLayout = SetLayout;

        PipelineLayoutCreateInfo createInfo = new()
        {
            SType			= StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount	= 1,
            PSetLayouts		= &setLayout,
        };

        VulkanContext.Check(_device.Context.Vk.CreatePipelineLayout(_device.Context.Device, in createInfo, null, out PipelineLayout layout), "create a pipeline layout");
        return layout;
    }

    private ShaderModule CreateModule(uint[] words)
    {
        fixed (uint* pointer = words)
        {
            ShaderModuleCreateInfo createInfo = new()
            {
                SType		= StructureType.ShaderModuleCreateInfo,
                CodeSize	= (nuint)(words.Length * sizeof(uint)),
                PCode		= pointer,
            };

            VulkanContext.Check(_device.Context.Vk.CreateShaderModule(_device.Context.Device, in createInfo, null, out ShaderModule module), "create a shader module");
            return module;
        }
    }

    private Pipeline CreateComputePipeline()
    {
        byte* entryPoint = (byte*)SilkMarshal.StringToPtr("main");

        try
        {
            ComputePipelineCreateInfo createInfo = new()
            {
                SType	= StructureType.ComputePipelineCreateInfo,
                Layout	= Layout,
                Stage	= new PipelineShaderStageCreateInfo
                {
                    SType	= StructureType.PipelineShaderStageCreateInfo,
                    Stage	= ShaderStageFlags.ComputeBit,
                    Module	= _computeModule,
                    PName	= entryPoint,
                },
            };

            VulkanContext.Check(_device.Context.Vk.CreateComputePipelines(_device.Context.Device, default, 1, in createInfo, null, out Pipeline pipeline), "create a compute pipeline");
            return pipeline;
        }
        finally
        {
            SilkMarshal.Free((nint)entryPoint);
        }
    }

    private Pipeline CreateGraphicsPipeline(VulkanPipelineKey key)
    {
        byte* entryPoint = (byte*)SilkMarshal.StringToPtr("main");

        try
        {
            PipelineShaderStageCreateInfo* stages = stackalloc PipelineShaderStageCreateInfo[2];
            stages[0] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.VertexBit, Module = _vertexModule, PName = entryPoint };
            stages[1] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.FragmentBit, Module = _fragmentModule, PName = entryPoint };

            int attributeCount = _attributes.Length;
            VertexInputBindingDescription* vertexBindings = stackalloc VertexInputBindingDescription[Math.Max(1, attributeCount)];
            VertexInputAttributeDescription* vertexAttributes = stackalloc VertexInputAttributeDescription[Math.Max(1, attributeCount)];
            int inputCount = 0;

            for (int slot = 0; slot < attributeCount; slot++)
            {
                if (!ReadsVertexInput(slot))
                {
                    continue;
                }

                VertexAttribute attribute = _attributes[slot];
                vertexBindings[inputCount] = new VertexInputBindingDescription((uint)slot, (uint)attribute.StrideBytes, VertexInputRate.Vertex);
                vertexAttributes[inputCount] = new VertexInputAttributeDescription((uint)slot, (uint)slot, VulkanFormats.GetVertexFormat(attribute), (uint)attribute.OffsetBytes);
                inputCount++;
            }

            PipelineVertexInputStateCreateInfo vertexInput = new()
            {
                SType							= StructureType.PipelineVertexInputStateCreateInfo,
                VertexBindingDescriptionCount	= (uint)inputCount,
                PVertexBindingDescriptions		= vertexBindings,
                VertexAttributeDescriptionCount	= (uint)inputCount,
                PVertexAttributeDescriptions	= vertexAttributes,
            };

            PipelineInputAssemblyStateCreateInfo inputAssembly = new()
            {
                SType		= StructureType.PipelineInputAssemblyStateCreateInfo,
                Topology	= GetTopology(Topology),
            };

            PipelineViewportDepthClipControlCreateInfoEXT depthClipControl = new()
            {
                SType				= StructureType.PipelineViewportDepthClipControlCreateInfoExt,
                NegativeOneToOne	= true,
            };

            PipelineViewportStateCreateInfo viewportState = new()
            {
                SType			= StructureType.PipelineViewportStateCreateInfo,
                PNext			= &depthClipControl,
                ViewportCount	= 1,
                ScissorCount	= 1,
            };

            PipelineRasterizationStateCreateInfo rasterization = new()
            {
                SType		= StructureType.PipelineRasterizationStateCreateInfo,
                PolygonMode	= _wireframe ? PolygonMode.Line : PolygonMode.Fill,
                CullMode	= GetCullMode(_cullMode),
                FrontFace	= key.CounterClockwiseFront ? FrontFace.Clockwise : FrontFace.CounterClockwise,
                LineWidth	= 1.0f,
            };

            PipelineMultisampleStateCreateInfo multisample = new()
            {
                SType					= StructureType.PipelineMultisampleStateCreateInfo,
                RasterizationSamples	= (SampleCountFlags)key.SampleCount,
                AlphaToCoverageEnable	= _alphaToCoverage && !key.ShadowPass && key.SampleCount > 1,
            };

            bool depthTest	= DepthTest || key.ShadowPass;
            bool depthWrite	= DepthWrite || key.ShadowPass;

            PipelineDepthStencilStateCreateInfo depthStencil = new()
            {
                SType				= StructureType.PipelineDepthStencilStateCreateInfo,
                DepthTestEnable		= depthTest && key.DepthFormat != Format.Undefined,
                DepthWriteEnable	= depthWrite && key.DepthFormat != Format.Undefined,
                DepthCompareOp		= key.ShadowPass ? CompareOp.LessOrEqual : GetCompareOp(_depthCompareFunc),
            };

            PipelineColorBlendAttachmentState blendAttachment = new()
            {
                BlendEnable			= BlendEnabled && !key.ShadowPass,
                SrcColorBlendFactor	= GetBlendFactor(_sourceBlendFactor),
                DstColorBlendFactor	= GetBlendFactor(_destinationBlendFactor),
                ColorBlendOp		= GetBlendOp(_blendOperation),
                SrcAlphaBlendFactor	= GetBlendFactor(_sourceBlendFactor),
                DstAlphaBlendFactor	= GetBlendFactor(_destinationBlendFactor),
                AlphaBlendOp		= GetBlendOp(_blendOperation),
                ColorWriteMask		= ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit,
            };

            bool hasColor = key.ColorFormat != Format.Undefined;

            PipelineColorBlendStateCreateInfo colorBlend = new()
            {
                SType			= StructureType.PipelineColorBlendStateCreateInfo,
                AttachmentCount	= hasColor ? 1u : 0u,
                PAttachments	= &blendAttachment,
            };

            DynamicState* dynamicStates = stackalloc DynamicState[] { DynamicState.Viewport, DynamicState.Scissor, DynamicState.VertexInputBindingStride };

            PipelineDynamicStateCreateInfo dynamicState = new()
            {
                SType				= StructureType.PipelineDynamicStateCreateInfo,
                DynamicStateCount	= inputCount > 0 ? 3u : 2u,
                PDynamicStates		= dynamicStates,
            };

            Format colorFormat = key.ColorFormat;

            PipelineRenderingCreateInfo rendering = new()
            {
                SType					= StructureType.PipelineRenderingCreateInfo,
                ColorAttachmentCount	= hasColor ? 1u : 0u,
                PColorAttachmentFormats	= &colorFormat,
                DepthAttachmentFormat	= key.DepthFormat,
            };

            GraphicsPipelineCreateInfo createInfo = new()
            {
                SType				= StructureType.GraphicsPipelineCreateInfo,
                PNext				= &rendering,
                StageCount			= 2,
                PStages				= stages,
                PVertexInputState	= &vertexInput,
                PInputAssemblyState	= &inputAssembly,
                PViewportState		= &viewportState,
                PRasterizationState	= &rasterization,
                PMultisampleState	= &multisample,
                PDepthStencilState	= &depthStencil,
                PColorBlendState	= &colorBlend,
                PDynamicState		= &dynamicState,
                Layout				= Layout,
            };

            VulkanContext.Check(_device.Context.Vk.CreateGraphicsPipelines(_device.Context.Device, default, 1, in createInfo, null, out Pipeline pipeline), "create a graphics pipeline");
            return pipeline;
        }
        finally
        {
            SilkMarshal.Free((nint)entryPoint);
        }
    }

    private static Silk.NET.Vulkan.PrimitiveTopology GetTopology(RedFox.Graphics3D.Rendering.PrimitiveTopology topology) => topology switch
    {
        RedFox.Graphics3D.Rendering.PrimitiveTopology.Points		=> Silk.NET.Vulkan.PrimitiveTopology.PointList,
        RedFox.Graphics3D.Rendering.PrimitiveTopology.Lines			=> Silk.NET.Vulkan.PrimitiveTopology.LineList,
        RedFox.Graphics3D.Rendering.PrimitiveTopology.LineStrip		=> Silk.NET.Vulkan.PrimitiveTopology.LineStrip,
        RedFox.Graphics3D.Rendering.PrimitiveTopology.TriangleStrip	=> Silk.NET.Vulkan.PrimitiveTopology.TriangleStrip,
        _								=> Silk.NET.Vulkan.PrimitiveTopology.TriangleList,
    };

    private static CullModeFlags GetCullMode(CullMode cullMode) => cullMode switch
    {
        CullMode.None	=> CullModeFlags.None,
        CullMode.Front	=> CullModeFlags.FrontBit,
        _				=> CullModeFlags.BackBit,
    };

    private static CompareOp GetCompareOp(CompareFunc compareFunc) => compareFunc switch
    {
        CompareFunc.Never			=> CompareOp.Never,
        CompareFunc.Less			=> CompareOp.Less,
        CompareFunc.Equal			=> CompareOp.Equal,
        CompareFunc.Greater			=> CompareOp.Greater,
        CompareFunc.GreaterOrEqual	=> CompareOp.GreaterOrEqual,
        CompareFunc.NotEqual		=> CompareOp.NotEqual,
        CompareFunc.Always			=> CompareOp.Always,
        _							=> CompareOp.LessOrEqual,
    };

    private static Silk.NET.Vulkan.BlendFactor GetBlendFactor(RedFox.Graphics3D.Rendering.BlendFactor blendFactor) => blendFactor switch
    {
        RedFox.Graphics3D.Rendering.BlendFactor.Zero					=> Silk.NET.Vulkan.BlendFactor.Zero,
        RedFox.Graphics3D.Rendering.BlendFactor.SourceColor				=> Silk.NET.Vulkan.BlendFactor.SrcColor,
        RedFox.Graphics3D.Rendering.BlendFactor.InverseSourceColor		=> Silk.NET.Vulkan.BlendFactor.OneMinusSrcColor,
        RedFox.Graphics3D.Rendering.BlendFactor.SourceAlpha				=> Silk.NET.Vulkan.BlendFactor.SrcAlpha,
        RedFox.Graphics3D.Rendering.BlendFactor.InverseSourceAlpha		=> Silk.NET.Vulkan.BlendFactor.OneMinusSrcAlpha,
        RedFox.Graphics3D.Rendering.BlendFactor.DestinationColor		=> Silk.NET.Vulkan.BlendFactor.DstColor,
        RedFox.Graphics3D.Rendering.BlendFactor.InverseDestinationColor	=> Silk.NET.Vulkan.BlendFactor.OneMinusDstColor,
        RedFox.Graphics3D.Rendering.BlendFactor.DestinationAlpha		=> Silk.NET.Vulkan.BlendFactor.DstAlpha,
        RedFox.Graphics3D.Rendering.BlendFactor.InverseDestinationAlpha	=> Silk.NET.Vulkan.BlendFactor.OneMinusDstAlpha,
        _									=> Silk.NET.Vulkan.BlendFactor.One,
    };

    private static Silk.NET.Vulkan.BlendOp GetBlendOp(RedFox.Graphics3D.Rendering.BlendOp blendOperation) => blendOperation switch
    {
        RedFox.Graphics3D.Rendering.BlendOp.Subtract		=> Silk.NET.Vulkan.BlendOp.Subtract,
        RedFox.Graphics3D.Rendering.BlendOp.ReverseSubtract	=> Silk.NET.Vulkan.BlendOp.ReverseSubtract,
        RedFox.Graphics3D.Rendering.BlendOp.Minimum			=> Silk.NET.Vulkan.BlendOp.Min,
        RedFox.Graphics3D.Rendering.BlendOp.Maximum			=> Silk.NET.Vulkan.BlendOp.Max,
        _						=> Silk.NET.Vulkan.BlendOp.Add,
    };
}
